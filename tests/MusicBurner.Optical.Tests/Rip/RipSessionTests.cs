using System.Buffers.Binary;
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

        OnlyFinished(job, 3);
        tagger.Calls.Select(c => c.Path).Should().Equal(job.Tracks.Select(t => RipSession.PartPath(t.Path)),
                                                        "tags are written to the part file, before the rename");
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
    public void Check_destination_creates_the_album_folder_and_leaves_nothing_in_it()
    {
        var job = Job();
        Directory.Exists(_album).Should().BeFalse();

        RipSession.CheckDestination(job).Should().BeNull();

        Directory.Exists(_album).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(_album).Should().BeEmpty("the write probe is deleted");
    }

    [Fact]
    public void Check_destination_reports_a_file_in_the_way_of_the_album_folder()
    {
        var job = Job();
        Directory.CreateDirectory(Path.GetDirectoryName(_album)!);
        File.WriteAllText(_album, "a file named like the album folder");

        RipSession.CheckDestination(job).Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Part_path_keeps_the_audio_extension()
    {
        RipSession.PartPath(Path.Combine("D:", "Music", "01 - Song.flac"))
                  .Should().Be(Path.Combine("D:", "Music", "01 - Song.part.flac"));
        RipSession.PartPath("02 - A.b.mp3").Should().Be("02 - A.b.part.mp3");
    }

    [Fact]
    public void Progress_never_goes_backwards()
    {
        // A sector garbled on its second disc read: track 1 goes through a reread round.
        var disc = new FakeAudioDisc(Toc.LeadOutLba).Corrupt(1000, r => r == 2);
        var progress = new SyncProgress();

        var result = Session(disc).Run(Job(), progress, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Completed);
        result.Tracks[0].Rereads.Should().BeGreaterThan(0);
        progress.Reports.Should().Contain(r => r.State == RipTrackState.Rereading);
        progress.Reports.Select(r => r.DiscFraction).Should().BeInAscendingOrder();
        foreach (var track in progress.Reports.GroupBy(r => r.Track))
        {
            track.Select(r => r.TrackFraction).Should().BeInAscendingOrder("track {0}", track.Key);
        }
    }

    [Fact]
    public void Stop_mid_track_keeps_finished_and_removes_part()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { OnRead = lba => { if (lba >= 3500) cts.Cancel(); } };
        var job = Job();
        var progress = new SyncProgress();

        var result = Session(disc).Run(job, progress, cts.Token);

        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        File.ReadAllBytes(job.Tracks[0].Path).Should().Equal(Expected(Toc.Tracks[0]));
        OnlyFinished(job, 1);
        progress.Reports[^1].Should().Match<RipProgress>(r => r.Track == 2 && r.State == RipTrackState.Cancelled);
        File.ReadAllText(_logPath).Should().Contain("Cancelled");
    }

    [Fact]
    public void Stop_while_encoding_removes_part()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var encoders = new FakeEncoderFactory { OnWrite = path => { if (IsTrack(path, 2)) cts.Cancel(); } };
        bool? partWhenReported = null;
        var progress = new SyncProgress
        {
            OnReport = r =>
            {
                if (r.State == RipTrackState.Cancelled)
                {
                    partWhenReported = File.Exists(RipSession.PartPath(job.Tracks[1].Path))
                                       || Directory.GetFiles(_temp).Length > 0;
                }
            },
        };

        var result = Session(disc, encoders).Run(job, progress, cts.Token);

        encoders.Created.Should().Contain(RipSession.PartPath(job.Tracks[1].Path), "track 2 reached the encoder");
        partWhenReported.Should().BeFalse("Cancelled is reported once the part and temp files are gone");
        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        OnlyFinished(job, 1);
        File.ReadAllText(_logPath).Should().Contain("Cancelled");
    }

    [Fact]
    public void Stop_between_tracks_reads_no_more()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var progress = new SyncProgress
        {
            OnReport = r => { if (r is { Track: 1, State: RipTrackState.Matched }) cts.Cancel(); },
        };

        var result = Session(disc).Run(job, progress, cts.Token);

        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        disc.Requests.Should().OnlyContain(r => r.Lba + r.Count <= 3000, "nothing of track 2 is read");
        OnlyFinished(job, 1);
        File.ReadAllText(_logPath).Should().Contain("Cancelled");
    }

    [Fact]
    public void Already_cancelled_reads_nothing_and_logs()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var disc = new FakeAudioDisc(Toc.LeadOutLba);

        var result = Session(disc).Run(Job(), null, cts.Token);

        result.Outcome.Should().Be(RipOutcome.Cancelled);
        result.Tracks.Should().BeEmpty();
        disc.Requests.Should().BeEmpty();
        Directory.Exists(_album).Should().BeFalse();
        File.ReadAllText(_logPath).Should().Contain("Cancelled").And.Contain("3 not ripped");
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
        OnlyFinished(job, 1);
        File.ReadAllText(_logPath).Should().Contain("Disc lost");
    }

    [Fact]
    public void Disc_lost_at_first_read_writes_only_the_log()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba) { RemovedAtLba = 0 };

        var result = Session(disc).Run(Job(), null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.DiscLost);
        result.Tracks.Should().BeEmpty();
        Directory.Exists(_album).Should().BeFalse("nothing was written");
        Directory.GetFiles(_temp).Should().BeEmpty();
        File.Exists(_logPath).Should().BeTrue();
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
                if (IsTrack(path, 2))
                {
                    throw new IOException("disk full");
                }
            },
        };

        var result = Session(disc, encoders).Run(job, null, CancellationToken.None);

        encoders.Created.Should().Contain(RipSession.PartPath(job.Tracks[1].Path), "track 2 reached the encoder");
        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("disk full");
        OnlyFinished(job, 1);
        File.ReadAllText(_logPath).Should().Contain("Failed").And.Contain("disk full");
    }

    [Fact]
    public void Encoder_create_error_fails_and_removes_temp()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var encoders = new FakeEncoderFactory { CreateFailsOnTrack = 2 };

        var result = Session(disc, encoders).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("cannot create encoder");
        OnlyFinished(job, 1);
        File.ReadAllText(_logPath).Should().Contain("cannot create encoder");
    }

    [Fact]
    public void Tag_error_fails_and_removes_the_part_file()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        var tagger = new FakeTagger { FailOnTrack = 2 };

        var result = Session(disc, tagger: tagger).Run(job, null, CancellationToken.None);

        tagger.Calls.Should().Contain(c => c.Path == RipSession.PartPath(job.Tracks[1].Path) && c.Existed);
        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("tag write failed");
        result.Tracks.Select(t => t.Track).Should().Equal(1);
        OnlyFinished(job, 1);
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
    public void Data_track_in_job_fails_with_a_log_and_no_drive_command()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job();
        job = job with { Tracks = [job.Tracks[0] with { Track = new TocTrack(1, 0, false, 3000) }] };

        var result = Session(disc).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("audio track");
        disc.Commands.Should().BeEmpty();
        File.ReadAllText(_logPath).Should().Contain("Failed").And.Contain("audio track");
    }

    [Fact]
    public void Invalid_encode_settings_fail_with_a_log()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var job = Job() with { Encode = new EncodeSettings(RipFormat.Flac, FlacLevel: 9) };

        var result = Session(disc).Run(job, null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Failed);
        result.Error.Should().Contain("FLAC compression level");
        disc.Commands.Should().BeEmpty();
        File.Exists(_logPath).Should().BeTrue();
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
    public void Final_speed_restore_never_throws()
    {
        var disc = new FakeAudioDisc(Toc.LeadOutLba);
        var t = new RejectingTransport(disc, 0xBB) { ThrowAfterReads = true };

        var result = new RipSession(new MmcDevice(t), new FakeEncoderFactory(), new FakeTagger())
        {
            CreateTempFile = TempFile,
        }.Run(Job(), null, CancellationToken.None);

        result.Outcome.Should().Be(RipOutcome.Completed);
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
        File.WriteAllText(RipSession.PartPath(job.Tracks[2].Path), "x");

        RipSession.ExistingFiles(job).Should().Equal(job.Tracks[1].Path);
    }

    private static bool IsTrack(string path, int n) =>
        Path.GetFileName(path).StartsWith($"{n:D2} - ", StringComparison.Ordinal);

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

    // The album folder holds exactly the final files of the first `finished` tracks; no temporary PCM is left.
    private void OnlyFinished(RipJob job, int finished)
    {
        Directory.GetFiles(_album).Should().BeEquivalentTo(job.Tracks.Take(finished).Select(t => t.Path));
        Directory.GetFiles(_temp).Should().BeEmpty();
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

        public Action<RipProgress>? OnReport { get; init; }

        public void Report(RipProgress value)
        {
            Reports.Add(value);
            OnReport?.Invoke(value);
        }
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

        public int? CreateFailsOnTrack { get; init; }

        public List<string> Created { get; } = [];

        public IAudioEncoder Create(string path, EncodeSettings settings)
        {
            if (CreateFailsOnTrack is { } n && IsTrack(path, n))
            {
                throw new IOException("cannot create encoder");
            }

            Created.Add(path);
            return new Encoder(path, OnWrite);
        }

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

    // Fails every command with opcode `op` with ILLEGAL REQUEST 05/20/00, or, with ThrowAfterReads, throws a
    // non-optical exception for it once a READ CD was issued (a device lost under the transport).
    private sealed class RejectingTransport(IMmcTransport inner, byte op) : IMmcTransport
    {
        private bool _read;

        public int Rejected { get; private set; }

        public bool ThrowAfterReads { get; init; }

        public int MaxTransferBytes => inner.MaxTransferBytes;

        public void AcquireExclusive(string appName) => inner.AcquireExclusive(appName);

        public void ReleaseExclusive() => inner.ReleaseExclusive();

        public void Dispose() => inner.Dispose();

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            _read |= cdb[0] == 0xBE;
            if (cdb[0] == op)
            {
                Rejected++;
                if (ThrowAfterReads && _read)
                {
                    throw new InvalidOperationException("device gone");
                }

                return new MmcResult(false, new MmcSense(5, 0x20, 0x00), 0);
            }

            return inner.Execute(cdb, dataIn, dataOut, timeout);
        }
    }
}
