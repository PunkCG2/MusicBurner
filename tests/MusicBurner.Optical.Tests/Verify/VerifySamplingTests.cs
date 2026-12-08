using MusicBurner.Core.Layout;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Verify;

public class VerifySamplingTests
{
    private static TrackLayout Track(int n, long index0, long index1, long end) => new(n, index0, index1, end, 0, null);

    [Fact]
    public void Plan_LongTrack_HeadTailAndEvenlySpacedWindowsReachAQuarter()
    {
        // 3 min track from LBA 0 (pregap −150).
        var l = new DiscLayout([Track(1, -150, 0, 13500)], 13500, null);

        var plan = VerifySampling.Default.Plan(l);

        // 25 % = 3375 sectors: 750 head + 750 tail + 5 windows of 375. Gap [750, 12750) minus 1875 leaves 10125 free
        // sectors, split in 6 equal gaps.
        plan.Should().Equal(
            new SectorRange(0, 750),
            new SectorRange(2437, 2812),
            new SectorRange(4500, 4875),
            new SectorRange(6562, 6937),
            new SectorRange(8625, 9000),
            new SectorRange(10687, 11062),
            new SectorRange(12750, 13500));
        plan.Sum(r => r.Length).Should().Be(3375, "25 % of 13500");
        VerifySampling.TrackSectors(l).Should().Be(13500);
    }

    [Fact]
    public void Plan_WithoutFraction_HeadTailAndThreeEvenlySpacedWindows()
    {
        var l = new DiscLayout([Track(1, -150, 0, 13500)], 13500, null);

        var plan = new VerifySampling(Fraction: 0).Plan(l);

        // gap [750, 12750) minus 3 × 375 leaves 10875 free sectors, split in 4 equal gaps.
        plan.Should().Equal(
            new SectorRange(0, 750),
            new SectorRange(3468, 3843),
            new SectorRange(6562, 6937),
            new SectorRange(9656, 10031),
            new SectorRange(12750, 13500));
        plan.Sum(r => r.Length).Should().Be(2625, "10 s + 3 × 5 s + 10 s = 35 s");
    }

    [Theory]
    [InlineData(13500L)]
    [InlineData(18000L)]
    [InlineData(25001L)]
    [InlineData(331_000L)]
    public void Plan_LongTrack_SamplesAtLeastAQuarterWithinTheTrack(long audioSectors)
    {
        var l = new DiscLayout([Track(1, -150, 0, audioSectors)], audioSectors, null);

        var plan = VerifySampling.Default.Plan(l);

        plan.Sum(r => r.Length).Should().Be((long)Math.Ceiling(audioSectors * 0.25));
        plan.Should().OnlyContain(r => r.Start >= 0 && r.End <= audioSectors);
        plan.Zip(plan.Skip(1)).Should().OnlyContain(p => p.First.End < p.Second.Start, "sorted, merged, not adjacent");
    }

    [Fact]
    public void Plan_TrackWithPregap_HeadWindowCoversThePregapAndTenSecondsOfAudio()
    {
        var l = new DiscLayout([Track(1, -150, 0, 13500), Track(2, 13500, 13650, 27150)], 27150, null);

        var plan = VerifySampling.Default.Plan(l);

        plan.Should().Contain(new SectorRange(12750, 14400), "track 1's tail and track 2's pregap + head are adjacent: merged");
        plan.Should().Contain(new SectorRange(26400, 27150));
        plan.Should().OnlyContain(r => r.Length > 0);
        plan.Zip(plan.Skip(1)).Should().OnlyContain(p => p.First.End < p.Second.Start, "sorted, merged, not adjacent");
        VerifySampling.TrackSectors(l).Should().Be(27150);
    }

    [Theory]
    [InlineData(2625)] // exactly the sum of the windows
    [InlineData(1000)]
    [InlineData(1)]
    public void Plan_ShortTrack_IsPlannedWhole(long audioSectors)
    {
        var l = new DiscLayout([Track(1, -150, 0, audioSectors)], audioSectors, null);

        VerifySampling.Default.Plan(l).Should().Equal(new SectorRange(0, audioSectors));
    }

    [Fact]
    public void Plan_ShortTracksBetweenLongOnes_MergedWithNeighbours()
    {
        var l = new DiscLayout(
        [
            Track(1, -150, 0, 13500),
            Track(2, 13500, 13650, 14650), // 1000 sectors of audio + 150 pregap: whole
            Track(3, 14650, 14650, 28150),
        ], 28150, null);

        var plan = VerifySampling.Default.Plan(l);

        plan.Should().Contain(new SectorRange(12750, 15400), "tail of 1, all of 2 and head of 3 are contiguous");
        plan.Sum(r => r.Length).Should().Be(3375 + 1150 + 3375);
    }

    [Fact]
    public void Plan_JustLongerThanTheWindows_WindowsClippedInsideTheTrack()
    {
        var plan = new VerifySampling(10, 10, 3, 5).Plan(new DiscLayout([Track(1, -150, 0, 36)], 36, null));

        plan.Sum(r => r.Length).Should().Be(35);
        plan.Should().OnlyContain(r => r.Start >= 0 && r.End <= 36);
    }

    [Fact]
    public void Plan_SmallPlan_ExpectedWindows()
    {
        // Used by the quick DiscVerifier tests: 100-sector tracks, 10 + 3 × 5 + 10 sectors each.
        var plan = new VerifySampling(10, 10, 3, 5).Plan(VerifyDrive.Tracks(2));

        plan.Should().Equal(
            new SectorRange(0, 10), new SectorRange(26, 31), new SectorRange(47, 52), new SectorRange(68, 73),
            new SectorRange(90, 110),
            new SectorRange(126, 131), new SectorRange(147, 152), new SectorRange(168, 173), new SectorRange(190, 200));
    }
}
