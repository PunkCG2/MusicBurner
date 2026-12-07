using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Read;
using MusicBurner.Optical.Rip;

namespace MusicBurner.Optical.Tests.Rip;

public class SecureTrackRipperTests
{
    private const int Bust = 2000;

    // Three audio tracks: 3000, 1000 (shorter than the cache bust) and 5000 sectors.
    private static DiscToc Disc() => new(
        [new TocTrack(1, 0, true, 3000), new TocTrack(2, 3000, true, 4000), new TocTrack(3, 4000, true, 9000)], 9000);

    private static CdAudioReader Reader(FakeAudioDisc disc, bool c2 = false) =>
        new(new MmcDevice(disc), c2, TimeProvider.System, TimeSpan.FromMinutes(3), maxNoSense: 3, _ => { }, "Rip");

    // Expected file bytes: file sample i = drive sample i + offset, zero outside [0, audioEnd).
    private static byte[] Expected(TocTrack t, int offset, long audioEnd)
    {
        var samples = (t.EndLba - t.StartLba) * 588;
        var r = new byte[samples * 4];
        for (long i = 0; i < samples; i++)
        {
            var d = t.StartLba * 588 + i + offset;
            if (d >= 0 && d < audioEnd * 588)
            {
                FakeAudioDisc.WriteSample(d, r.AsSpan((int)(i * 4)));
            }
        }

        return r;
    }

    private static (RipTrackResult Result, byte[] Pcm) Rip(FakeAudioDisc disc, DiscToc toc, TocTrack track,
                                                           int offset = 0, bool c2 = false, int maxRereads = 3)
    {
        var ripper = new SecureTrackRipper(Reader(disc, c2), new RipReadOptions(offset, maxRereads));
        using var pcm = new MemoryStream();
        var result = ripper.Rip(toc, track, pcm, null, CancellationToken.None);
        pcm.Position.Should().Be(pcm.Length);
        return (result, pcm.ToArray());
    }

    private static bool Far(long lba, int count, long b0, long b1) => lba >= b1 + Bust || lba + count <= b0 - Bust;

    // The READ CDs right before request `index` form a run of at least 2000 sectors, all at least 2000 sectors away
    // from [b0, b1).
    private static void BustPrecedes(FakeAudioDisc disc, int index, long b0, long b1)
    {
        var run = 0;
        for (var i = index - 1; i >= 0 && Far(disc.Requests[i].Lba, disc.Requests[i].Count, b0, b1); i--)
        {
            run += disc.Requests[i].Count;
        }

        run.Should().BeGreaterThanOrEqualTo(Bust, "a far zone is read before request {0}", index);
    }

    private static List<int> RequestsStartingAt(FakeAudioDisc disc, long lba) =>
        disc.Requests.Select((r, i) => (r, i)).Where(x => x.r.Lba == lba).Select(x => x.i).ToList();

    [Fact]
    public void Clean_disc_matches_with_two_passes()
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.Track.Should().Be(1);
        result.Suspect.Should().BeFalse();
        result.Rereads.Should().Be(0);
        result.ResolvedBlocks.Should().Be(0);
        result.UnresolvedBlocks.Should().Be(0);
        result.SuspectLbas.Should().BeEmpty();
        result.CacheFlushIncomplete.Should().BeFalse();
        pcm.Should().Equal(Expected(toc.Tracks[0], 0, 9000));
        result.Crc32.Should().Be(System.IO.Hashing.Crc32.HashToUInt32(pcm));
        for (var s = 0; s < 3000; s++)
        {
            disc.RequestsCovering(s).Should().Be(2, "sector {0} is read once per pass", s);
        }

        disc.Requests.Should().OnlyContain(r => r.Lba + r.Count <= 3000);
    }

    [Fact]
    public void Differing_block_resolved_by_reread()
    {
        var disc = new FakeAudioDisc(9000).Corrupt(100, n => n == 2);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.ResolvedBlocks.Should().Be(1);
        result.UnresolvedBlocks.Should().Be(0);
        result.Rereads.Should().Be(1);
        result.Suspect.Should().BeFalse();
        result.SuspectLbas.Should().BeEmpty();
        pcm.Should().Equal(Expected(toc.Tracks[0], 0, 9000));
        result.Crc32.Should().Be(System.IO.Hashing.Crc32.HashToUInt32(pcm));
    }

    [Fact]
    public void Never_matching_block_is_suspect()
    {
        var disc = new FakeAudioDisc(9000).Corrupt(100, _ => true);
        var toc = Disc();
        var chunk = Reader(disc).ChunkSectors;
        var b0 = 100 / chunk * chunk;

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.UnresolvedBlocks.Should().Be(1);
        result.ResolvedBlocks.Should().Be(0);
        result.Suspect.Should().BeTrue();
        result.SuspectLbas.Should().Equal(100L);
        result.Rereads.Should().Be(3);
        RequestsStartingAt(disc, b0).Should().HaveCount(5, "read 1, read 2 and 3 rereads");
        result.Crc32.Should().Be(System.IO.Hashing.Crc32.HashToUInt32(pcm));

        // Every other sector is intact; sector 100 holds the last reread (garbage).
        var expected = Expected(toc.Tracks[0], 0, 9000);
        pcm.AsSpan(0, 100 * 2352).SequenceEqual(expected.AsSpan(0, 100 * 2352)).Should().BeTrue();
        pcm.AsSpan(101 * 2352).SequenceEqual(expected.AsSpan(101 * 2352)).Should().BeTrue();
        pcm.AsSpan(100 * 2352, 2352).SequenceEqual(expected.AsSpan(100 * 2352, 2352)).Should().BeFalse();
    }

    [Fact]
    public void C2_block_counts_as_differing()
    {
        var toc = Disc();

        var once = new FakeAudioDisc(9000).C2Errors(100, n => n == 2);
        var (r1, pcm1) = Rip(once, toc, toc.Tracks[0], c2: true);
        r1.Rereads.Should().Be(1, "the C2 block is reread although its CRC matches");
        r1.ResolvedBlocks.Should().Be(1);
        r1.Suspect.Should().BeFalse();
        r1.C2Sectors.Should().Be(0);
        pcm1.Should().Equal(Expected(toc.Tracks[0], 0, 9000));

        var always = new FakeAudioDisc(9000).C2Errors(100, _ => true);
        var (r2, pcm2) = Rip(always, toc, toc.Tracks[0], c2: true);
        r2.Rereads.Should().Be(3);
        r2.UnresolvedBlocks.Should().Be(1);
        r2.Suspect.Should().BeTrue();
        r2.C2Sectors.Should().Be(1);
        r2.SuspectLbas.Should().Equal(100L);
        pcm2.Should().Equal(Expected(toc.Tracks[0], 0, 9000));
    }

    [Fact]
    public void Unreadable_sector_zeroed_and_suspect()
    {
        var disc = new FakeAudioDisc(9000).FailAlways(100);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.UnreadableSectors.Should().Be(1);
        result.Suspect.Should().BeTrue();
        result.UnresolvedBlocks.Should().Be(1);
        result.SuspectLbas.Should().Equal(100L);
        var expected = Expected(toc.Tracks[0], 0, 9000);
        expected.AsSpan(100 * 2352, 2352).Clear();
        pcm.Should().Equal(expected);
    }

    [Fact]
    public void Cache_bust_precedes_rereads_and_short_track_second_pass()
    {
        var toc = Disc();

        // Reread near the end of a long track: without a bust the reread would come from the cache filled by read 2
        // (garbage) and match it.
        var disc = new FakeAudioDisc(9000) { CacheSectors = 1500 }.Corrupt(2950, n => n == 2);
        var chunk = Reader(disc).ChunkSectors;
        var b0 = 2950 / chunk * chunk;
        var b1 = b0 + chunk;
        var (r1, pcm1) = Rip(disc, toc, toc.Tracks[0]);
        r1.ResolvedBlocks.Should().Be(1);
        r1.Suspect.Should().BeFalse();
        r1.CacheFlushIncomplete.Should().BeFalse();
        pcm1.Should().Equal(Expected(toc.Tracks[0], 0, 9000));
        var visits = RequestsStartingAt(disc, b0);
        visits.Should().HaveCount(3);
        BustPrecedes(disc, visits[2], b0, b1);

        // Unresolved block: a bust before each of the 3 rereads.
        var never = new FakeAudioDisc(9000) { CacheSectors = 1500 }.Corrupt(2950, _ => true);
        Rip(never, toc, toc.Tracks[0]);
        var neverVisits = RequestsStartingAt(never, b0);
        neverVisits.Should().HaveCount(5);
        foreach (var v in neverVisits.Skip(2))
        {
            BustPrecedes(never, v, b0, b1);
        }

        // Short track (1000 sectors): read 1 garbage would be served again by the cache in read 2 without a bust.
        var shortDisc = new FakeAudioDisc(9000) { CacheSectors = 1500 }.Corrupt(3500, n => n == 1);
        var (r2, pcm2) = Rip(shortDisc, toc, toc.Tracks[1]);
        r2.ResolvedBlocks.Should().Be(1);
        r2.Suspect.Should().BeFalse();
        r2.CacheFlushIncomplete.Should().BeFalse();
        pcm2.Should().Equal(Expected(toc.Tracks[1], 0, 9000));
        var starts = RequestsStartingAt(shortDisc, 3000);
        starts.Should().HaveCountGreaterThanOrEqualTo(2);
        BustPrecedes(shortDisc, starts[1], 3000, 4000);
    }

    [Fact]
    public void Tiny_disc_cache_bust_reads_farthest_available_sectors_and_marks_suspect()
    {
        // No zone of 2000 sectors fits 2000 sectors away: the bust reads what remains outside the block, at the far
        // end of the audio area, never leaves [0, end of audio), and the track is suspect because the cache may still
        // hold read 1 (here the fake's 1500-sector cache is flushed, so the audio itself comes out right).
        var toc = new DiscToc([new TocTrack(1, 0, true, 1000), new TocTrack(2, 1000, true, 2500)], 2500);
        var disc = new FakeAudioDisc(2500) { CacheSectors = 1500 }.Corrupt(500, n => n == 1);

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.ResolvedBlocks.Should().Be(1);
        result.CacheFlushIncomplete.Should().BeTrue();
        result.Suspect.Should().BeTrue();
        result.UnresolvedBlocks.Should().Be(0);
        pcm.Should().Equal(Expected(toc.Tracks[0], 0, 2500));
        disc.Requests.Should().OnlyContain(r => r.Lba >= 0 && r.Lba + r.Count <= 2500);
        var read2 = RequestsStartingAt(disc, 0)[1];
        var before = disc.Requests.Take(read2).Where(r => r.Lba >= 1000).Sum(r => r.Count);
        before.Should().Be(1500, "sectors 1000–2499 are read before read 2");

        // A single short track filling the disc: nothing to bust with; the rip completes, suspect.
        var alone = new FakeAudioDisc(1000);
        var toc1 = new DiscToc([new TocTrack(1, 0, true, 1000)], 1000);
        var (r1, pcm1) = Rip(alone, toc1, toc1.Tracks[0]);
        r1.CacheFlushIncomplete.Should().BeTrue();
        r1.Suspect.Should().BeTrue();
        pcm1.Should().Equal(Expected(toc1.Tracks[0], 0, 1000));
        alone.Requests.Should().OnlyContain(r => r.Lba >= 0 && r.Lba + r.Count <= 1000);
    }

    [Fact]
    public void Incomplete_flush_with_cached_garbage_is_suspect()
    {
        // The 2500-sector cache outlives the flush before read 2 (only 1500 sectors fit, not 2000 at 2000 away):
        // read 2 is served read 1's cached garbage, the CRCs match and no block differs. Only the incomplete flush
        // can make the track suspect.
        var toc = new DiscToc([new TocTrack(1, 0, true, 1000), new TocTrack(2, 1000, true, 2500)], 2500);
        var disc = new FakeAudioDisc(2500) { CacheSectors = 2500 }.Corrupt(500, n => n == 1);

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0]);

        result.ResolvedBlocks.Should().Be(0);
        result.UnresolvedBlocks.Should().Be(0);
        result.Rereads.Should().Be(0);
        result.CacheFlushIncomplete.Should().BeTrue();
        result.Suspect.Should().BeTrue();
        pcm.AsSpan(500 * 2352, 2352).SequenceEqual(Expected(toc.Tracks[0], 0, 2500).AsSpan(500 * 2352, 2352))
           .Should().BeFalse("the cached garbage was kept");
    }

    [Fact]
    public void Zero_filled_reads_are_not_match_partners()
    {
        // Sector 100 is unreadable in reads 1 and 2 (chunk + per-sector retry each: attempts 1–4), then reads back
        // as clean silence. The zero-filled reads must not confirm it.
        var disc = new FakeAudioDisc(9000).FailOn(100, a => a <= 4).Silence(100, _ => true);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0], maxRereads: 1);

        result.Rereads.Should().Be(1);
        result.ResolvedBlocks.Should().Be(0);
        result.UnresolvedBlocks.Should().Be(1);
        result.Suspect.Should().BeTrue();
        result.UnreadableSectors.Should().Be(0, "the kept reread read every sector");
        pcm.AsSpan(100 * 2352, 2352).ToArray().Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void C2_on_read_one_only_forces_reread()
    {
        var disc = new FakeAudioDisc(9000).C2Errors(100, n => n == 1);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0], c2: true);

        result.Rereads.Should().Be(1, "read 2 matches by CRC but read 1 had C2 flags");
        result.ResolvedBlocks.Should().Be(1);
        result.Suspect.Should().BeFalse();
        pcm.Should().Equal(Expected(toc.Tracks[0], 0, 9000));
    }

    [Fact]
    public void MaxRereads_zero_leaves_differing_block_suspect()
    {
        var disc = new FakeAudioDisc(9000).Corrupt(100, n => n == 2);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0], maxRereads: 0);

        result.Rereads.Should().Be(0);
        result.UnresolvedBlocks.Should().Be(1);
        result.Suspect.Should().BeTrue();
        result.SuspectLbas.Should().NotBeEmpty();
        result.Crc32.Should().Be(System.IO.Hashing.Crc32.HashToUInt32(pcm));
        pcm.AsSpan(100 * 2352, 2352).SequenceEqual(Expected(toc.Tracks[0], 0, 9000).AsSpan(100 * 2352, 2352))
           .Should().BeFalse("read 2 (garbage) is kept");
    }

    [Fact]
    public void Offset_negative_on_later_track_reads_previous_track_sector()
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[1], offset: -30);

        result.Suspect.Should().BeFalse();
        pcm.Should().HaveCount(1000 * 2352);
        pcm.Should().Equal(Expected(toc.Tracks[1], -30, 9000));
        disc.RequestsCovering(2999).Should().Be(2, "the sector before the track is read in both passes");
        disc.RequestsCovering(4000).Should().Be(0);
    }

    [Theory]
    [InlineData(-1, 3)]
    [InlineData(2000, -1)]
    public void Negative_options_are_rejected(int cacheBust, int maxRereads)
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();
        var ripper = new SecureTrackRipper(Reader(disc), new RipReadOptions(0, maxRereads, cacheBust));
        using var pcm = new MemoryStream();

        var act = () => ripper.Rip(toc, toc.Tracks[0], pcm, null, CancellationToken.None);

        act.Should().Throw<ArgumentOutOfRangeException>();
        disc.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Offset_positive_shifts_samples()
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[1], offset: 6);

        result.Suspect.Should().BeFalse();
        pcm.Should().HaveCount(1000 * 2352);
        pcm.Should().Equal(Expected(toc.Tracks[1], 6, 9000));
        var first = new byte[4];
        FakeAudioDisc.WriteSample(3000 * 588 + 6, first);
        pcm.Take(4).Should().Equal(first);
        disc.RequestsCovering(4000).Should().Be(2, "the extra sector after the track is read in both passes");
    }

    [Fact]
    public void Offset_negative_on_track_one_zero_fills_start()
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[0], offset: -30);

        result.Suspect.Should().BeFalse();
        pcm.Should().HaveCount(3000 * 2352);
        pcm.AsSpan(0, 30 * 4).ToArray().Should().OnlyContain(b => b == 0);
        pcm.Should().Equal(Expected(toc.Tracks[0], -30, 9000));
        disc.Requests.Should().OnlyContain(r => r.Lba >= 0);
    }

    [Fact]
    public void Offset_positive_on_last_track_zero_fills_end()
    {
        var disc = new FakeAudioDisc(9000);
        var toc = Disc();

        var (result, pcm) = Rip(disc, toc, toc.Tracks[2], offset: 30);

        result.Suspect.Should().BeFalse();
        pcm.Should().HaveCount(5000 * 2352);
        pcm.AsSpan(pcm.Length - 30 * 4).ToArray().Should().OnlyContain(b => b == 0);
        pcm.Should().Equal(Expected(toc.Tracks[2], 30, 9000));
        disc.Requests.Should().OnlyContain(r => r.Lba + r.Count <= toc.LeadOutLba);

        // CD-Extra: the last audio track ends MixedModeGapSectors before the data track; never read past its EndLba.
        var extra = DiscToc.Parse(ExtraToc());
        var audio = extra.AudioTracks[^1];
        var disc2 = new FakeAudioDisc(extra.LeadOutLba);
        var (r2, pcm2) = Rip(disc2, extra, audio, offset: 30);
        r2.Suspect.Should().BeFalse();
        pcm2.AsSpan(pcm2.Length - 30 * 4).ToArray().Should().OnlyContain(b => b == 0);
        pcm2.Should().Equal(Expected(audio, 30, audio.EndLba));
        disc2.Requests.Should().OnlyContain(r => r.Lba + r.Count <= audio.EndLba);
    }

    // READ TOC format 0 of a CD-Extra: audio tracks 1 (0) and 2 (3000), data track 3 at 16400, lead-out 20000.
    private static byte[] ExtraToc()
    {
        (int Track, int Control, int Lba)[] entries = [(1, 0x10, 0), (2, 0x10, 3000), (3, 0x14, 16400), (0xAA, 0x14, 20000)];
        var r = new byte[4 + 8 * entries.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        r[2] = 1;
        r[3] = 3;
        for (var i = 0; i < entries.Length; i++)
        {
            r[4 + 8 * i + 1] = (byte)entries[i].Control;
            r[4 + 8 * i + 2] = (byte)entries[i].Track;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(r.AsSpan(4 + 8 * i + 4), entries[i].Lba);
        }

        return r;
    }

    [Fact]
    public void Cancellation_throws()
    {
        using var cts = new CancellationTokenSource();
        var disc = new FakeAudioDisc(9000);
        disc.OnRead = lba =>
        {
            if (lba >= 1000)
            {
                cts.Cancel();
            }
        };
        var toc = Disc();
        var ripper = new SecureTrackRipper(Reader(disc), new RipReadOptions(0));
        using var pcm = new MemoryStream();

        var act = () => ripper.Rip(toc, toc.Tracks[0], pcm, null, cts.Token);

        act.Should().Throw<OperationCanceledException>();
        disc.Requests.Should().OnlyContain(r => r.Lba < 1100, "the rip stops right after the cancellation");
    }

    [Fact]
    public void Reports_progress_per_phase()
    {
        var disc = new FakeAudioDisc(9000).Corrupt(100, n => n == 2);
        var toc = Disc();
        var reports = new List<RipTrackProgress>();
        var ripper = new SecureTrackRipper(Reader(disc), new RipReadOptions(0));
        using var pcm = new MemoryStream();

        ripper.Rip(toc, toc.Tracks[0], pcm, new SyncProgress(reports.Add), CancellationToken.None);

        reports.Select(r => r.Phase).Distinct().Should().Equal(RipPhase.Read1, RipPhase.Read2, RipPhase.Reread);
        reports.Where(r => r.Phase == RipPhase.Read1).Last().Fraction.Should().Be(1);
        reports.Where(r => r.Phase == RipPhase.Reread).Should().OnlyContain(r => r.Attempt == 1);
    }

    private sealed class SyncProgress(Action<RipTrackProgress> report) : IProgress<RipTrackProgress>
    {
        public void Report(RipTrackProgress value) => report(value);
    }
}
