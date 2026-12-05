using System.Buffers.Binary;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Verify;

/// <summary>Quick (sampling) verification: <see cref="VerifyMode.Quick"/> with a small plan over 100-sector tracks.</summary>
public class DiscVerifierQuickTests
{
    // 10 + 3 × 5 + 10 sectors per 100-sector track: windows [0,10) [26,31) [47,52) [68,73) [90,100) of each track.
    private static readonly VerifySampling Small = new(10, 10, 3, 5);

    private static VerifyDrive Drive(int offset = 667, bool c2 = false)
    {
        var l = VerifyDrive.Tracks(8);
        return new VerifyDrive(l, VerifyDrive.Image(l)) { ReadOffset = offset, C2Feature = c2 };
    }

    private static VerifyReport Run(VerifyDrive d, FakeTransport t, VerifyMode mode = VerifyMode.Quick,
                                    ListProgress? p = null, CancellationToken ct = default) =>
        new DiscVerifier { Sampling = Small, Delay = _ => { } }
            .Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, p ?? new ListProgress(), mode, ct);

    // Every sector requested by a READ CD.
    private static HashSet<long> ReadSectors(FakeTransport t)
    {
        var s = new HashSet<long>();
        foreach (var c in t.CallsOf(0xBE))
        {
            var lba = BinaryPrimitives.ReadInt32BigEndian(c.Cdb.AsSpan(2));
            var n = (c.Cdb[6] << 16) | (c.Cdb[7] << 8) | c.Cdb[8];
            for (var i = 0; i < n; i++) s.Add(lba + i);
        }

        return s;
    }

    [Theory]
    [InlineData(667)]
    [InlineData(-1234)]
    [InlineData(0)]
    public void Quick_CleanDisc_OkWithOffsetFoundAndCoverageReported(int offset)
    {
        var d = Drive(offset);
        var r = Run(d, d.Transport());

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(offset);
        r.Mode.Should().Be(VerifyMode.Quick);
        r.Sampled.Should().BeTrue();
        r.TotalSectors.Should().Be(800);
        r.SampledSectors.Should().Be(8 * 35);
        r.Coverage.Should().BeApproximately(0.35, 1e-9);
        r.Tracks.Should().HaveCount(8).And.OnlyContain(x => x.Ok && x.Crc32 != 0);
    }

    [Fact]
    public void Quick_ReadsOnlyTheOffsetAnchorAndThePlannedWindows()
    {
        var d = Drive(667);
        var t = d.Transport();

        Run(d, t).Ok.Should().BeTrue();

        var read = ReadSectors(t);
        var plan = Small.Plan(d.Layout);
        // Every planned sector is read (shifted by the offset: 667 samples = 1.13 sectors earlier).
        foreach (var range in plan)
        {
            for (var s = Math.Max(0, range.Start - 1); s < range.End - 1; s++) read.Should().Contain(s);
        }

        // Nothing far from a window (or from the anchor at the start of the disc) is read.
        read.Should().NotContain(35).And.NotContain(60).And.NotContain(140).And.NotContain(380).And.NotContain(785);
        // An offset that is not a whole number of sectors adds one read sector per window.
        read.Count.Should().BeLessThanOrEqualTo(8 * 35 + plan.Count);
    }

    [Fact]
    public void Quick_OffsetAnchorOutsideTheWindows_StillRead()
    {
        // The first 60 sectors are silent: the offset anchor is at LBA 60, between track 1's windows [47, 52) and
        // [68, 73); its window (±5 sectors plus context) is read for the offset search anyway.
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l, 60)) { ReadOffset = 667 };
        var t = d.Transport();

        var r = Run(d, t);

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(667);
        ReadSectors(t).Should().Contain(56, "the anchor window (±5 sectors around LBA 60) is read for the offset search");
    }

    [Fact]
    public void Quick_CorruptedSectorInsideAWindow_Detected()
    {
        var d = Drive(667);
        d.AlteredSectors.Add(148); // read sector 148 holds expected sector 149: track 2's window [147, 152)

        var r = Run(d, d.Transport());

        r.Ok.Should().BeFalse();
        r.Tracks[1].Ok.Should().BeFalse();
        r.Tracks[1].DifferingSectors.Should().Be(1);
        r.Tracks.Where(x => x.Number != 2).Should().OnlyContain(x => x.Ok);
    }

    [Fact]
    public void Quick_CorruptedSectorOutsideTheWindows_NotDetected_DocumentedLimitation()
    {
        var d = Drive(667);
        d.AlteredSectors.Add(138); // between track 2's windows [126, 131) and [147, 152)

        Run(d, d.Transport()).Ok.Should().BeTrue("sampling only compares the planned windows");

        // The full verification of the same disc finds it.
        var full = Run(d, d.Transport(), VerifyMode.Full);
        full.Ok.Should().BeFalse();
        full.Tracks[1].DifferingSectors.Should().Be(1);
    }

    [Fact]
    public void Quick_UnreadableSectorInAWindow_RetriedPerSectorAndCountedAsDiffering()
    {
        var d = Drive(667);
        d.UnreadableSectors.Add(470); // track 5's window [468, 473)
        var t = d.Transport();

        var r = Run(d, t);

        r.Tracks[4].Ok.Should().BeFalse();
        r.Tracks[4].DifferingSectors.Should().BeGreaterThan(0);
        t.CallsOf(0xBE).Select(c => (Lba: BinaryPrimitives.ReadInt32BigEndian(c.Cdb.AsSpan(2)), N: c.Cdb[8]))
         .Should().Contain((470, (byte)1), "the failing chunk is re-read sector by sector");
    }

    [Fact]
    public void Quick_C2_CountedOnlyInsideTheWindows()
    {
        var d = Drive(0, c2: true);
        d.C2Sectors.Add(249); // track 3's window [247, 252)
        d.C2Sectors.Add(240); // not read

        var r = Run(d, d.Transport());

        r.Ok.Should().BeTrue();
        r.Tracks[2].C2Errors.Should().Be(1);
    }

    [Fact]
    public void Quick_Progress_AscendsOverTheSampledReadsToOne()
    {
        var d = Drive(667);
        var p = new ListProgress();

        Run(d, d.Transport(), p: p);

        p.Items.Should().OnlyContain(x => x.Phase == BurnPhase.Verifying);
        p.Items.Select(x => x.Fraction).Should().BeInAscendingOrder();
        p.Items[^1].Fraction.Should().Be(1);
        p.Items.Select(x => (int)Math.Floor(x.Fraction * 100)).Distinct().Count().Should().BeGreaterThan(5,
            "the comparison share moves with every sampled READ CD");
    }

    [Fact]
    public void Quick_NegativeOffsetAtTheDiscEnd_ReadsClippedToTheLeadOut()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l, 0)) { ReadOffset = -667 };
        var t = d.Transport();

        Run(d, t).Ok.Should().BeTrue();

        ReadSectors(t).Should().OnlyContain(s => s >= 0 && s < 800);
    }

    [Fact]
    public void Quick_MediumLost_AbortsWithMediumLostException()
    {
        var d = Drive();
        var t = d.Transport();
        var reads = 0;
        t.On(c => c[0] == 0xBE && ++reads > 4, _ => FakeResponse.Check(2, 0x3A, 0x00));

        var act = () => Run(d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be(MediumLostException.NoMedium);
    }

    [Fact]
    public void Quick_Cancelled_Throws()
    {
        var d = Drive();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => Run(d, d.Transport(), ct: cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void Full_ReadsEverySectorAndReportsFullCoverage()
    {
        var d = Drive(667);
        var t = d.Transport();

        var r = Run(d, t, VerifyMode.Full);

        r.Ok.Should().BeTrue();
        r.Mode.Should().Be(VerifyMode.Full);
        r.Sampled.Should().BeFalse();
        r.SampledSectors.Should().Be(800);
        r.TotalSectors.Should().Be(800);
        r.Coverage.Should().Be(1);
        ReadSectors(t).Should().BeEquivalentTo(Enumerable.Range(0, 800).Select(i => (long)i));
    }

    [Fact]
    public void Quick_Diagnostics_ReportsTheSampling()
    {
        var d = Drive();
        var lines = new List<string>();

        new DiscVerifier { Sampling = Small, Diagnostics = lines.Add }
            .Verify(d.Transport(), d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), VerifyMode.Quick,
                    CancellationToken.None)
            .Ok.Should().BeTrue();

        lines.Should().Contain(l => l.Contains("quick mode, comparing 280 of 800", StringComparison.Ordinal));
    }
}
