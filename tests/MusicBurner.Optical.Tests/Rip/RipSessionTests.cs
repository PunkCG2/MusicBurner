using System.Buffers.Binary;
using System.Text;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.Optical.Tests.Rip;

public sealed class RipSessionTests : IDisposable
{
    // Three audio tracks of 3000 sectors (not shorter than the cache bust: no flush, no incomplete flush).
    private static readonly DiscToc Toc = new(
        [new TocTrack(1, 0, true, 3000), new TocTrack(2, 3000, true, 6000), new TocTrack(3, 6000, true, 9000)], 9000);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-rip-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _album;
    private readonly string _temp;
    private readonly string _logPath;

    public RipSessionTests()
    {
        _album = Path.Combine(_root, "Artist", "Album");
        _temp = Path.Combine(_root, "tmp");
        _logPath = Path.Combine(_root, "Rip logs", "nested", "rip.log");
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Rips_all_tracks_in_order()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var tagger = new FakeTagger();
        var job = Job();
        var progress = new SyncProgress();

        var result = Session(disc, tagger: tagger).Run(job, progress, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Completed);
        result.Error.Should().BeNull();
        result.LogPath.Should().Be(_logPath);
        result.Tracks.Select(t => t.Track).Should().Equal(1, 2, 3);
        result.Tracks.Should().OnlyContain(t => !t.Suspect);
        for (var i = 0; i < 3; i++)
        {
            File.ReadAllBytes(job.Tracks[i].Path).Should().Equal(Expected(Toc.Tracks[i]), "track {0}", i + 1);
        }

        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
        tagger.Calls.Select(c => c.Path).Should().Equal(job.Tracks.Select(t => t.Path));
        tagger.Calls.Select(c => c.Tags).Should().Equal(job.Tracks.Select(t => t.Tags));
        tagger.Calls.Should().OnlyContain(c => c.Existed);

        foreach (var n in new[] { 1, 2, 3 })
        {
            progress.Reports.Last(r => r.Track == n).State.Should().Be(RipTrackState.Matched);
        }

        progress.Reports.Select(r => r.Track).Should().BeInAscendingOrder();
        progress.Reports.Should().Contain(r => r.State == RipTrackState.Encoding);
        progress.Reports[^1].DiscFraction.Should().Be(1);
        File.ReadAllText(_logPath).Should().Contain("3/3 matched").And.Contain("Outcome: Completed");
    }

    [Fact]
    public void Stop_mid_track_keeps_finished_and_removes_part()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { OnRead = lba => { if (lba >= 3500) cts.Cancel(); } };
        var job = Job();

        var result = Session(disc).Run(job, null, cts.Token);

        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        File.ReadAllBytes(job.Tracks[0].Path).Should().Equal(Expected(Toc.Tracks[0]));
        File.Exists(job.Tracks[1].Path).Should().BeFalse();
        File.Exists(job.Tracks[2].Path).Should().BeFalse();
        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
        File.ReadAllText(_logPath).Should().Contain("Cancelled");
    }

    [Fact]
    public void Stop_while_encoding_removes_part()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var encoders = new FakeEncoderFactory { OnWrite = path => { if (path.StartsWith(job.Tracks[1].Path, StringComparison.Ordinal)) cts.Cancel(); } };

        var result = Session(disc, encoders).Run(job, null, cts.Token);

        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        File.Exists(job.Tracks[0].Path).Should().BeTrue();
        File.Exists(job.Tracks[1].Path).Should().BeFalse();
        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
        File.ReadAllText(_logPath).Should().Contain("Cancelled");
    }

    [Fact]
    public void Disc_lost_mid_track()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { RemovedAtLba = 3500 };
        var job = Job();

        var result = Session(disc).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.DiscLost);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        File.ReadAllBytes(job.Tracks[0].Path).Should().Equal(Expected(Toc.Tracks[0]));
        File.Exists(job.Tracks[1].Path).Should().BeFalse();
        File.Exists(job.Tracks[2].Path).Should().BeFalse();
        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
        File.ReadAllText(_logPath).Should().Contain("Disc lost");
    }

    [Fact]
    public void Encoder_error_fails_and_removes_part()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var encoders = new FakeEncoderFactory
        {
            OnWrite = path =>
            {
                if (path.StartsWith(job.Tracks[1].Path, StringComparison.Ordinal))
                {
                    throw new IOException("disk full");
                }
            },
        };

        var result = Session(disc, encoders).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("disk full");
        File.Exists(job.Tracks[0].Path).Should().BeTrue();
        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
        File.ReadAllText(_logPath).Should().Contain("Failed").And.Contain("disk full");
    }

    [Fact]
    public void Tag_error_fails_and_removes_the_track_file()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();

        var result = Session(disc, tagger: new FakeTagger { FailOnTrack = 2 }).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("tag write failed");
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        File.Exists(job.Tracks[0].Path).Should().BeTrue();
        File.Exists(job.Tracks[1].Path).Should().BeFalse();
        Directory.GetFiles(_album, "*.part").Should().BeEmpty();
        Directory.GetFiles(_temp).Should().BeEmpty();
    }

    [Fact]
    public void Existing_final_file_is_overwritten()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        Directory.CreateDirectory(_album);
        File.WriteAllText(job.Tracks[0].Path, "old");

        var result = Session(disc).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Completed);
        File.ReadAllBytes(job.Tracks[0].Path).Should().Equal(Expected(Toc.Tracks[0]));
    }

    [Fact]
    public void Speed_set_and_restored()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);

        Session(disc).Run(Job(), null, CancellationToken.None).Outcome.Should().Be(RipOutcome.Completed);

        var ops = disc.Commands;
        var firstRead = ops.FindIndex(c => c[0] == 0xBE);
        var lastRead = ops.FindLastIndex(c => c[0] == 0xBE);
        ops.FindIndex(IsMaxReadSpeed).Should().BeInRange(0, firstRead - 1);
        ops.FindLastIndex(IsMaxReadSpeed).Should().BeGreaterThan(lastRead);
    }

    [Fact]
    public void Rejected_speed_is_not_an_error()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var t = new RejectingTransport(disc, 0xBB);

        var result = new RipSession(new MmcDevice(t), new FakeEncoderFactory(), new FakeTagger())
        {
            CreateTempFile = TempFile,
        }.Run(Job(), null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Completed);
        t.Rejected.Should().Be(2);
    }

    [Fact]
    public void Disc_lost_at_first_read_writes_only_the_log()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { RemovedAtLba = 0 };

        var result = Session(disc).Run(Job(), null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.DiscLost);
        result.Tracks.Should().BeEmpty();
        Directory.Exists(_album).Should().BeFalse("nothing was written");
        File.Exists(_logPath).Should().BeTrue();
    }

    [Theory]
    [InlineData(0x02, "yes")]
    [InlineData(0x01, "no")]
    public void C2_follows_feature_001E(byte feature, string expected)
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { CdReadFeature = feature };

        Session(disc).Run(Job(), null, CancellationToken.None).Outcome.Should().Be(RipOutcome.Completed);

        disc.Commands.Where(c => c[0] == 0xBE).Should().OnlyContain(c => ((c[9] & 0x02) != 0) == (expected == "yes"));
        File.ReadAllText(_logPath).Should().MatchRegex($@"C2 error pointers:\s+{expected}");
    }

    [Fact]
    public void ExistingFiles_lists_only_present()
    {
        var job = Job();
        Directory.CreateDirectory(_album);
        File.WriteAllText(job.Tracks[1].Path, "x");
        File.WriteAllText(job.Tracks[1].Path + ".part", "x");

        RipSession.ExistingFiles(job).Should().Equal(job.Tracks[1].Path);
    }

    [Fact]
    public void Drive_key_and_names_come_from_inquiry()
    {
        var inq = new byte[36];
        Encoding.ASCII.GetBytes("HL-DT-ST").CopyTo(inq, 8);
        Encoding.ASCII.GetBytes("DVDRAM GU90N    ").CopyTo(inq, 16);
        Encoding.ASCII.GetBytes("1.00").CopyTo(inq, 32);

        var (drive, firmware, key) = RipEngine.DriveIdentity(inq);

        drive.Should().Be("HL-DT-ST DVDRAM GU90N");
        firmware.Should().Be("1.00");
        key.Should().Be("HL-DT-ST|DVDRAM GU90N");
    }

    private static bool IsMaxReadSpeed(byte[] cdb) =>
        cdb[0] == 0xBB && BinaryPrimitives.ReadUInt16BigEndian(cdb.AsSpan(2)) == 0xFFFF;

    private static byte[] Expected(TocTrack t)
    {
        var samples = (t.EndLba - t.StartLba) * 588;
        var r = new byte[samples * 4];
        for (long i = 0; i < samples; i++)
        {
            FakeAudioDisc.WriteSample(t.StartLba * 588 + i, r.AsSpan((int)(i * 4)));
        }

        return r;
    }

    private RipSession Session(FakeAudioDisc disc, FakeEncoderFactory? encoders = null, FakeTagger? tagger = null) =>
        new(new MmcDevice(disc), encoders ?? new FakeEncoderFactory(), tagger ?? new FakeTagger())
        {
            CreateTempFile = TempFile,
        };

    private string TempFile()
    {
        var p = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllBytes(p, []);
        return p;
    }

    private RipJob Job()
    {
        var tracks = Toc.Tracks.Select(t => new RipTrackJob(
            t,
            Path.Combine(_album, $"{t.Number:D2} - Song {t.Number}.flac"),
            new RipTags($"Song {t.Number}", "Artist", "Album", "Artist", "1999", "Rock", t.Number, 3, null, null,
                        null, null, null))).ToList();
        return new RipJob(Toc, tracks, new EncodeSettings(RipFormat.Flac), 0, _logPath,
                          new RipLogHeader("1.0.0", "HL-DT-ST DVDRAM GU90N", "1.00", "discid-", "CD-Text", null, _album));
    }

    private sealed class SyncProgress : IProgress<RipProgress>
    {
        public List<RipProgress> Reports { get; } = [];

        public void Report(RipProgress value) => Reports.Add(value);
    }

    private sealed class FakeTagger : IRipTagger
    {
        public List<(string Path, RipTags Tags, bool Existed)> Calls { get; } = [];

        public int? FailOnTrack { get; init; }

        public void Write(string path, RipTags tags)
        {
            Calls.Add((path, tags, File.Exists(path)));
            if (tags.TrackNumber == FailOnTrack)
            {
                throw new IOException("tag write failed");
            }
        }
    }

    // Writes the PCM as is.
    private sealed class FakeEncoderFactory : IAudioEncoderFactory
    {
        public Action<string>? OnWrite { get; init; }

        public IAudioEncoder Create(string path, EncodeSettings settings) => new Encoder(path, OnWrite);

        private sealed class Encoder(string path, Action<string>? onWrite) : IAudioEncoder
        {
            private readonly FileStream _file = new(path, FileMode.Create, FileAccess.Write);

            public void Write(ReadOnlySpan<byte> pcm)
            {
                (pcm.Length % 4).Should().Be(0);
                onWrite?.Invoke(path);
                _file.Write(pcm);
            }

            public void Finish() => _file.Flush();

            public void Dispose() => _file.Dispose();
        }
    }

    // Fails every command with opcode `op` with ILLEGAL REQUEST 05/20/00.
    private sealed class RejectingTransport(IMmcTransport inner, byte op) : IMmcTransport
    {
        public int Rejected { get; private set; }

        public int MaxTransferBytes => inner.MaxTransferBytes;

        public void AcquireExclusive(string appName) => inner.AcquireExclusive(appName);

        public void ReleaseExclusive() => inner.ReleaseExclusive();

        public void Dispose() => inner.Dispose();

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            if (cdb[0] == op)
            {
                Rejected++;
                return new MmcResult(false, new MmcSense(5, 0x20, 0x00), 0);
            }

            return inner.Execute(cdb, dataIn, dataOut, timeout);
        }
    }
}
