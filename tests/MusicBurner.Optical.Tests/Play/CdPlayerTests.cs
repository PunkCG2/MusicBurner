using System.Buffers.Binary;
using MusicBurner.Optical.Play;

namespace MusicBurner.Optical.Tests.Play;

public sealed class CdPlayerTests
{
    private const int FramesPerSector = 588;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // Audio tracks at 0, 18000, 36000; lead-out 54000 (the TOC of the PlaybackPlan tests).
    private static readonly byte[] ThreeTracks = Toc((1, 0, 0), (2, 0, 18000), (3, 0, 36000), (0xAA, 0, 54000));

    // READ TOC format 0 reply from (track, control, LBA) descriptors.
    private static byte[] Toc(params (byte Track, byte Control, int Lba)[] entries)
    {
        var r = new byte[4 + 8 * entries.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        r[2] = entries[0].Track;
        r[3] = entries[^2].Track;
        for (var i = 0; i < entries.Length; i++)
        {
            var d = r.AsSpan(4 + 8 * i);
            d[1] = (byte)(0x10 | entries[i].Control);
            d[2] = entries[i].Track;
            BinaryPrimitives.WriteInt32BigEndian(d[4..], entries[i].Lba);
        }

        return r;
    }

    private static bool IsReadToc0(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 0;

    private static bool IsReadCd(byte[] c) => c[0] == 0xBE;

    private static long LbaOf(byte[] c) => BinaryPrimitives.ReadInt32BigEndian(c.AsSpan(2));

    // SET CD SPEED field (kB/s) at offset 2 (read) or 4 (write).
    private static int Speed(byte[] c, int offset) => BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(offset));

    private static int CountOf(byte[] c) => (c[6] << 16) | (c[7] << 8) | c[8];

    // Every sample of a sector is its LBA as a short.
    private static FakeResponse Sectors(FakeCall call)
    {
        var lba = LbaOf(call.Cdb);
        var n = CountOf(call.Cdb);
        var data = new byte[n * 2352];
        for (var s = 0; s < n; s++)
        {
            var value = (short)(lba + s);
            for (var i = 0; i < 2352; i += 2)
            {
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(s * 2352 + i), value);
            }
        }

        return FakeResponse.Data(data);
    }

    private static short[] Sector(short[] samples, int index) =>
        samples.AsSpan(index * FramesPerSector * 2, FramesPerSector * 2).ToArray();

    private static FakeTransport AudioDisc(byte[]? toc = null)
    {
        var t = new FakeTransport();
        t.On(IsReadToc0, _ => FakeResponse.Data(toc ?? ThreeTracks));
        t.On(IsReadCd, Sectors);
        return t;
    }

    [Fact]
    public async Task Load_audio_disc_is_stopped_with_toc()
    {
        using var rig = new Rig(AudioDisc());

        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.State.Should().Be(PlayerState.Stopped);
        rig.Player.Toc!.AudioTracks.Should().HaveCount(3);
        rig.Player.SelectedTrack.Should().Be(1);
        rig.Player.Position!.Lba.Should().Be(0);
    }

    [Fact]
    public async Task Load_data_disc_is_NotAudio()
    {
        using var rig = new Rig(AudioDisc(Toc((1, 4, 0), (0xAA, 4, 54000))));

        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.State.Should().Be(PlayerState.NotAudio);
    }

    [Fact]
    public async Task Load_blank_disc_is_NotAudio()
    {
        var t = new FakeTransport();
        t.On(IsReadToc0, _ => FakeResponse.Check(5, 0x24, 0));
        using var rig = new Rig(t);

        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.State.Should().Be(PlayerState.NotAudio);
    }

    [Fact]
    public async Task Load_without_disc_is_NoDisc()
    {
        var t = new FakeTransport();
        t.On(IsReadToc0, _ => FakeResponse.Check(2, 0x3A, 0));
        using var rig = new Rig(t);

        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.State.Should().Be(PlayerState.NoDisc);
        rig.Player.Position.Should().BeNull();
    }

    [Fact]
    public async Task Eject_stops_and_ejects()
    {
        var t = AudioDisc();
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);

        await rig.Player.EjectAsync();
        rig.Player.State.Should().Be(PlayerState.NoDisc);
        rig.Player.Dispose();

        t.CallsOf(0x1B).Should().ContainSingle().Which.Cdb[4].Should().Be(0x02);
    }

    [Fact]
    public async Task Play_streams_sectors_in_order()
    {
        using var rig = new Rig(AudioDisc());
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.Play();
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 10).Should().BeTrue();

        var samples = rig.Output.Received;
        samples.Should().HaveCount(FramesPerSector * 10 * 2);
        for (var s = 0; s < 10; s++)
        {
            Sector(samples, s).Should().OnlyContain(v => v == s, $"sector {s} comes {s}th");
        }

        rig.Player.State.Should().Be(PlayerState.Playing);
        rig.Player.Position!.Lba.Should().BeInRange(9, 11);
    }

    [Fact]
    public async Task Play_sets_low_read_speed()
    {
        var t = AudioDisc();
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.Play();
        rig.Output.WaitForStarts(1);
        rig.Player.Dispose();

        t.CallsOf(0xBB).Select(c => (Read: Speed(c.Cdb, 2), Write: Speed(c.Cdb, 4)))
            .Should().Contain((706, 0xFFFF));
    }

    [Fact]
    public async Task Play_goes_on_when_speed_is_rejected()
    {
        var t = AudioDisc();
        t.On(0xBB, FakeResponse.Check(5, 0x24, 0));
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.Play();
        rig.Output.WaitForStarts(1);

        rig.Player.State.Should().Be(PlayerState.Playing);
        rig.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task IntroScan_joins_segments_directly()
    {
        var options = new CdPlayerOptions(IntroSeconds: 2, BufferFrames: FramesPerSector * 400,
                                          RefillFrames: FramesPerSector * 300);
        using var rig = new Rig(AudioDisc(), options);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.StartScan(PlayMode.IntroScan);
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 300);

        var samples = rig.Output.Received;
        Sector(samples, 0).Should().OnlyContain(v => v == 0);
        Sector(samples, 149).Should().OnlyContain(v => v == 149);
        Sector(samples, 150).Should().OnlyContain(v => v == 18000,"the next intro follows at once");
        Sector(samples, 299).Should().OnlyContain(v => v == 18149);
        rig.Player.Mode.Should().Be(PlayMode.IntroScan);
        rig.Alerts.Should().BeEmpty("nothing ran dry at the join");
        rig.Player.Position!.Track.Should().Be(2);
    }

    [Fact]
    public async Task End_of_scan_stops_and_returns_to_Normal()
    {
        var options = new CdPlayerOptions(IntroSeconds: 1, BufferFrames: FramesPerSector * 400,
                                          RefillFrames: FramesPerSector * 300);
        using var rig = new Rig(AudioDisc(), options);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.StartScan(PlayMode.IntroScan);
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 226); // 3 × 75 sectors, then the ring is empty at the end of the plan

        rig.WaitUntil(() => rig.Player.State == PlayerState.Stopped);
        rig.Player.Mode.Should().Be(PlayMode.Normal);
        rig.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task Unreadable_sector_plays_silence_and_alerts()
    {
        var t = AudioDisc();
        t.On(c => IsReadCd(c) && LbaOf(c) <= 5 && LbaOf(c) + CountOf(c) > 5, _ => FakeResponse.Check(3, 0x11, 0));
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.Play();
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 10);

        var samples = rig.Output.Received;
        Sector(samples, 4).Should().OnlyContain(v => v == 4);
        Sector(samples, 5).Should().OnlyContain(v => v == 0);
        Sector(samples, 6).Should().OnlyContain(v => v == 6);
        rig.WaitForAlert(PlayerAlert.ReadError);
        rig.Player.State.Should().Be(PlayerState.Playing);
    }

    // Small chunks (5 sectors) and buffer (40 sectors), output started after 10 sectors: the reader is past LBA 20
    // when the test makes the ring run dry.
    private static readonly CdPlayerOptions SmallBuffer =
        new(BufferFrames: FramesPerSector * 40, RefillFrames: FramesPerSector * 10);

    [Fact]
    public async Task Slow_read_is_classified_as_SlowRead()
    {
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var t = AudioDisc();
        t.MaxTransferBytes = 2352 * 5;
        t.On(c => IsReadCd(c) && LbaOf(c) >= 20, call =>
        {
            reached.Set();
            release.Wait(Timeout);
            return Sectors(call);
        });
        using var rig = new Rig(t, SmallBuffer);
        try
        {
            await rig.Player.LoadAsync(CancellationToken.None);
            rig.Player.Play();
            rig.Output.WaitForStarts(1);
            reached.Wait(Timeout).Should().BeTrue();

            rig.Output.Pull(FramesPerSector * 25); // 20 sectors buffered, a READ CD in progress

            rig.WaitForAlert(PlayerAlert.SlowRead);
            rig.Output.StopCount.Should().BeGreaterThan(0);
            rig.Alerts.Should().NotContain(PlayerAlert.Underrun);
        }
        finally
        {
            release.Set();
        }

        rig.Output.WaitForStarts(2); // refilled, then restarted
        rig.Player.State.Should().Be(PlayerState.Playing);
    }

    [Fact]
    public async Task Starved_without_read_in_flight_is_Underrun()
    {
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var t = AudioDisc();
        t.MaxTransferBytes = 2352 * 5;
        using var rig = new Rig(t, SmallBuffer);
        rig.Player.BeforeRead = lba =>
        {
            if (lba >= 20)
            {
                reached.Set();
                release.Wait(Timeout);
            }
        };
        try
        {
            await rig.Player.LoadAsync(CancellationToken.None);
            rig.Player.Play();
            rig.Output.WaitForStarts(1);
            reached.Wait(Timeout).Should().BeTrue();

            rig.Output.Pull(FramesPerSector * 25); // reader held before its READ CD

            rig.WaitForAlert(PlayerAlert.Underrun);
            rig.Output.StopCount.Should().BeGreaterThan(0);
            rig.Alerts.Should().NotContain(PlayerAlert.SlowRead);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task Pause_stops_output_at_once_while_a_read_is_held()
    {
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var readPast = new ManualResetEventSlim();
        var t = AudioDisc();
        t.MaxTransferBytes = 2352 * 5;
        t.On(c => IsReadCd(c) && LbaOf(c) >= 20, call =>
        {
            if (LbaOf(call.Cdb) >= 25)
            {
                readPast.Set(); // the chunk 20..24 has been written to the ring
            }

            reached.Set();
            release.Wait(Timeout);
            return Sectors(call);
        });
        using var rig = new Rig(t, SmallBuffer);
        try
        {
            await rig.Player.LoadAsync(CancellationToken.None);
            rig.Player.Play();
            rig.Output.WaitForStarts(1);
            reached.Wait(Timeout).Should().BeTrue();

            rig.Player.Pause();

            rig.Output.IsRunning.Should().BeFalse("Pause stops the output on the caller's thread");
            rig.Output.StopCount.Should().Be(1);
        }
        finally
        {
            release.Set();
        }

        await rig.Player.FlushAsync();
        rig.Player.State.Should().Be(PlayerState.Paused);

        // The abandoned chunk is read again: what is heard stays continuous.
        rig.Player.Play();
        rig.Output.WaitForStarts(2);
        readPast.Wait(Timeout).Should().BeTrue();
        rig.Output.Pull(FramesPerSector * 25);
        var samples = rig.Output.Received;
        for (var s = 0; s < 25; s++)
        {
            Sector(samples, s).Should().OnlyContain(v => v == s, $"sector {s} comes {s}th");
        }

        rig.Alerts.Should().NotContain([PlayerAlert.ReadError, PlayerAlert.SlowRead, PlayerAlert.Underrun]);
    }

    [Fact]
    public async Task Eject_cancels_a_held_read_and_ejects()
    {
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var retries = new System.Collections.Concurrent.ConcurrentQueue<long>();
        var t = AudioDisc();
        t.MaxTransferBytes = 2352 * 5;
        // The chunk at 20 fails, so CdAudioReader retries it sector by sector; the first retry is held by the test.
        t.On(c => IsReadCd(c) && LbaOf(c) == 20 && CountOf(c) > 1, _ => FakeResponse.Check(3, 0x11, 0));
        t.On(c => IsReadCd(c) && LbaOf(c) >= 20 && CountOf(c) == 1, call =>
        {
            retries.Enqueue(LbaOf(call.Cdb));
            if (LbaOf(call.Cdb) == 20)
            {
                reached.Set();
                release.Wait(Timeout);
            }

            return Sectors(call);
        });
        using var rig = new Rig(t, SmallBuffer);
        Task eject;
        try
        {
            await rig.Player.LoadAsync(CancellationToken.None);
            rig.Player.Play();
            rig.Output.WaitForStarts(1);
            reached.Wait(Timeout).Should().BeTrue();

            eject = rig.Player.EjectAsync();

            rig.Output.IsRunning.Should().BeFalse("Eject stops the output on the caller's thread");
        }
        finally
        {
            release.Set(); // the SCSI command in flight ends; the retries after it are abandoned
        }

        (await Task.WhenAny(eject, Task.Delay(Timeout))).Should().BeSameAs(eject);
        await eject;
        rig.Player.Dispose();

        rig.Player.State.Should().Be(PlayerState.NoDisc);
        t.CallsOf(0x1B).Should().ContainSingle().Which.Cdb[4].Should().Be(0x02);
        retries.Should().Equal([20L], "the read was abandoned after the held sector, not retried to its end");
        rig.Alerts.Should().NotContain([PlayerAlert.ReadError, PlayerAlert.SlowRead, PlayerAlert.Underrun]);
    }

    [Fact]
    public async Task Disc_removed_mid_play_goes_NoDisc()
    {
        var t = AudioDisc();
        t.On(c => IsReadCd(c) && LbaOf(c) >= 30, _ => FakeResponse.Check(2, 0x3A, 0));
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);

        rig.Player.Play();

        rig.WaitForAlert(PlayerAlert.DiscLost);
        rig.WaitUntil(() => rig.Player.State == PlayerState.NoDisc);
        rig.Player.Toc.Should().BeNull();
        rig.Player.Position.Should().BeNull();
        rig.Output.IsRunning.Should().BeFalse();
    }

    [Fact]
    public async Task Device_lost_pauses()
    {
        using var rig = new Rig(AudioDisc());
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.Play();
        rig.Output.WaitForStarts(1);

        rig.Output.RaiseDeviceLost();

        rig.WaitForAlert(PlayerAlert.NoOutput);
        rig.WaitUntil(() => rig.Player.State == PlayerState.Paused);
        rig.Player.Play();
        rig.Output.WaitForStarts(2);
        rig.Player.State.Should().Be(PlayerState.Playing);
    }

    [Fact]
    public async Task Previous_within_3s_goes_to_previous_track()
    {
        using var rig = new Rig(AudioDisc());
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.PlayTrack(2);
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 75);
        rig.Player.Position!.Track.Should().Be(2);

        rig.Player.Previous();
        await rig.Player.FlushAsync();

        rig.Player.Position!.Track.Should().Be(1);
        rig.Player.Position.Lba.Should().Be(0);
        rig.Output.WaitForStarts(2);
        rig.Output.Pull(FramesPerSector);
        Sector(rig.Output.Received, 75).Should().OnlyContain(v => v == 0);
    }

    [Fact]
    public async Task Next_goes_to_next_track()
    {
        using var rig = new Rig(AudioDisc());
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.Play();
        rig.Output.WaitForStarts(1);

        rig.Player.Next();
        await rig.Player.FlushAsync();

        rig.Player.Position!.Lba.Should().Be(18000);
        rig.Output.WaitForStarts(2);
        rig.Output.Pull(FramesPerSector);
        Sector(rig.Output.Received, 0).Should().OnlyContain(v => v == 18000);
    }

    [Fact]
    public async Task Stop_returns_to_start_of_track()
    {
        using var rig = new Rig(AudioDisc());
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.PlayTrack(2);
        rig.Output.WaitForStarts(1);
        rig.Output.Pull(FramesPerSector * 30);

        rig.Player.Stop();
        await rig.Player.FlushAsync();

        rig.Player.State.Should().Be(PlayerState.Stopped);
        rig.Player.SelectedTrack.Should().Be(2);
        rig.Player.Position!.Lba.Should().Be(18000);
        rig.Output.IsRunning.Should().BeFalse();
    }

    [Fact]
    public async Task End_of_disc_stops_on_track_1()
    {
        var options = new CdPlayerOptions(BufferFrames: FramesPerSector * 400, RefillFrames: FramesPerSector * 300);
        using var rig = new Rig(AudioDisc(Toc((1, 0, 0), (2, 0, 100), (3, 0, 200), (0xAA, 0, 300))), options);
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.PlayTrack(3);
        rig.Output.WaitForStarts(1);

        rig.Output.Pull(FramesPerSector * 101);

        rig.WaitUntil(() => rig.Player.State == PlayerState.Stopped);
        rig.Player.SelectedTrack.Should().Be(1);
        rig.Player.Position!.Lba.Should().Be(0);
        Sector(rig.Output.Received, 99).Should().OnlyContain(v => v == 299);
        rig.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task Unload_restores_max_read_speed()
    {
        var t = AudioDisc();
        using var rig = new Rig(t);
        await rig.Player.LoadAsync(CancellationToken.None);
        rig.Player.Play();
        rig.Output.WaitForStarts(1);

        await rig.Player.UnloadAsync();
        rig.Player.Dispose();

        rig.Player.State.Should().Be(PlayerState.NoDisc);
        rig.Output.IsRunning.Should().BeFalse();
        var last = t.CallsOf(0xBB)[^1];
        Speed(last.Cdb, 2).Should().Be(0xFFFF);
        t.Events.Should().Contain("dispose");
    }

    [Fact]
    public async Task Cd_text_is_read_after_the_toc()
    {
        var t = AudioDisc();
        using var rig = new Rig(t);
        using var loaded = new ManualResetEventSlim();
        rig.Player.CdTextLoaded += (_, _) => loaded.Set();

        await rig.Player.LoadAsync(CancellationToken.None);

        loaded.Wait(Timeout).Should().BeTrue();
        rig.Player.CdText.Should().BeEmpty();
    }

    /// <summary>A player on a fake transport and output, recording alerts.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly object _lock = new();
        private readonly List<PlayerAlert> _alerts = [];

        public Rig(FakeTransport transport, CdPlayerOptions? options = null)
        {
            Transport = transport;
            Player = new CdPlayer(() => transport, Output, options ?? new CdPlayerOptions());
            Player.Alert += (_, a) =>
            {
                lock (_lock)
                {
                    _alerts.Add(a);
                    Monitor.PulseAll(_lock);
                }
            };
            Player.StateChanged += (_, _) =>
            {
                lock (_lock)
                {
                    Monitor.PulseAll(_lock);
                }
            };
        }

        public FakeTransport Transport { get; }

        public FakeAudioOutput Output { get; } = new();

        public CdPlayer Player { get; }

        public PlayerAlert[] Alerts
        {
            get
            {
                lock (_lock)
                {
                    return [.. _alerts];
                }
            }
        }

        public void WaitForAlert(PlayerAlert alert) => WaitUntil(() => Alerts.Contains(alert));

        // Waits, woken by the player's events, until the condition holds.
        public void WaitUntil(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + Timeout;
            lock (_lock)
            {
                while (!condition())
                {
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                    {
                        throw new TimeoutException("Condition not met in time.");
                    }

                    Monitor.Wait(_lock, left);
                }
            }
        }

        public void Dispose() => Player.Dispose();
    }
}
