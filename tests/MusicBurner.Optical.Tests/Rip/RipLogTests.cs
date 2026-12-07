using MusicBurner.Core.Rip;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.Optical.Tests.Rip;

public class RipLogTests
{
    private static readonly DateTime Start = new(2026, 12, 7, 10, 0, 0);
    private static readonly DateTime End = new(2026, 12, 7, 10, 12, 34);

    // Twelve tracks of 1000 sectors.
    private static RipJob Job(int tracks = 12, EncodeSettings? encode = null, int offset = 6, string? releaseId = "rel-mbid")
    {
        var toc = new DiscToc(
            Enumerable.Range(1, tracks).Select(n => new TocTrack(n, (n - 1) * 1000L, true, n * 1000L)).ToList(),
            tracks * 1000L);
        var jobs = toc.Tracks.Select(t => new RipTrackJob(
            t, $@"D:\Music\Artist\Album\{t.Number:D2} - Song.flac",
            new RipTags("Song", "Artist", "Album", "Artist", null, null, t.Number, tracks, null, null, null, null, null)))
            .ToList();
        return new RipJob(toc, jobs, encode ?? new EncodeSettings(RipFormat.Flac, FlacLevel: 5), offset,
                          @"C:\App\Rip logs\x.log",
                          new RipLogHeader("1.4.2", "HL-DT-ST DVDRAM GU90N", "1.00", "XzPS7vW.HPHsYemQh0HBUGr8vuU-",
                                           "MusicBrainz", releaseId, @"D:\Music\Artist\Album"));
    }

    private static RipTrackResult Matched(int n, uint crc = 0xDEADBEEF) =>
        new(n, false, 0, 0, 0, 0, [], crc, 0);

    [Fact]
    public void Contains_header_tracks_and_summary()
    {
        var job = Job();
        var results = Enumerable.Range(1, 12).Select(n => Matched(n, (uint)(0x0A0B0C00 + n))).ToList();

        var log = RipLog.Format(job, results, RipOutcome.Completed, Start, End, c2: true);

        log.Should().Contain("1.4.2");
        log.Should().MatchRegex(@"Drive:\s+HL-DT-ST DVDRAM GU90N");
        log.Should().MatchRegex(@"Firmware:\s+1\.00");
        log.Should().MatchRegex(@"Read offset:\s+\+6 samples");
        log.Should().MatchRegex(@"C2 error pointers:\s+yes");
        log.Should().MatchRegex(@"Format:\s+FLAC, compression level 5");
        log.Should().MatchRegex(@"Disc ID:\s+XzPS7vW\.HPHsYemQh0HBUGr8vuU-");
        log.Should().MatchRegex(@"Names from:\s+MusicBrainz \(release rel-mbid\)");
        log.Should().MatchRegex(@"Destination:\s+D:\\Music\\Artist\\Album");
        log.Should().Contain("2026-12-07 10:00:00").And.Contain("2026-12-07 10:12:34");

        var lines = log.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var track3 = lines.Single(l => l.StartsWith("Track 03", StringComparison.Ordinal));
        track3.Should().Contain("LBA 2000-2999").And.Contain("Matched").And.Contain("rereads 0")
              .And.Contain("0A0B0C03").And.Contain(@"D:\Music\Artist\Album\03 - Song.flac");
        lines.Count(l => l.StartsWith("Track ", StringComparison.Ordinal)).Should().Be(12);

        log.Should().Contain("12/12 matched");
        log.Should().Contain("Outcome: Completed");
    }

    [Fact]
    public void Suspect_track_lists_rereads_and_lbas()
    {
        var results = Enumerable.Range(1, 12).Select(n => Matched(n)).ToList();
        results[4] = new RipTrackResult(5, true, 1, 1, 2, 1, [4100, 4101, 4102, 4200], 0x1234ABCD, 4);

        var log = RipLog.Format(Job(), results, RipOutcome.Completed, Start, End, c2: false);

        var track5 = log.Split('\n').Single(l => l.StartsWith("Track 05", StringComparison.Ordinal));
        track5.Should().Contain("LBA 4000-4999").And.Contain("Suspect").And.Contain("rereads 4")
              .And.Contain("4100-4102, 4200").And.Contain("1234ABCD");
        track5.Should().Contain("unreadable sectors 2").And.Contain("C2 sectors 1");
        log.Should().Contain("11 matched, 1 suspect");
        log.Should().MatchRegex(@"C2 error pointers:\s+no");
    }

    [Fact]
    public void Suspect_only_by_incomplete_cache_flush_states_the_reason()
    {
        var results = Enumerable.Range(1, 12).Select(n => Matched(n)).ToList();
        results[0] = new RipTrackResult(1, true, 0, 0, 0, 0, [], 0x1, 0, CacheFlushIncomplete: true);

        var log = RipLog.Format(Job(), results, RipOutcome.Completed, Start, End);

        var track1 = log.Split('\n').Single(l => l.StartsWith("Track 01", StringComparison.Ordinal));
        track1.Should().Contain("Suspect").And.Contain("cache flush incomplete");
        log.Should().MatchRegex(@"C2 error pointers:\s+unknown");
    }

    [Fact]
    public void Cancelled_rip_lists_tracks_not_ripped()
    {
        var log = RipLog.Format(Job(3), [Matched(1)], RipOutcome.Cancelled, Start, End);

        var lines = log.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        lines.Single(l => l.StartsWith("Track 02", StringComparison.Ordinal)).Should().Contain("Not ripped");
        log.Should().Contain("1 matched, 0 suspect, 2 not ripped");
        log.Should().Contain("Outcome: Cancelled");
    }

    [Fact]
    public void Failed_rip_shows_the_error()
    {
        var log = RipLog.Format(Job(2), [], RipOutcome.Failed, Start, End, error: "Drive error: boom");

        log.Should().Contain("Outcome: Failed: Drive error: boom");
    }

    [Theory]
    [InlineData(Mp3Mode.Vbr, "MP3, VBR V2")]
    [InlineData(Mp3Mode.Cbr, "MP3, CBR 256 kbit/s")]
    public void Mp3_quality(Mp3Mode mode, string expected)
    {
        var job = Job(1, new EncodeSettings(RipFormat.Mp3, Mp3Mode: mode, Mp3VbrQuality: 2, Mp3CbrKbps: 256), -30,
                      releaseId: null);

        var log = RipLog.Format(job, [Matched(1)], RipOutcome.Completed, Start, End);

        log.Should().Contain(expected);
        log.Should().MatchRegex(@"Read offset:\s+-30 samples");
        log.Should().MatchRegex(@"Names from:\s+MusicBrainz\r?\n");
        log.Should().Contain("1/1 matched");
    }
}
