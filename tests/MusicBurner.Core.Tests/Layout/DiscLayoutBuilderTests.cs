using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.Layout;

public class DiscLayoutBuilderTests
{
    private const long F = 588; // frames per sector

    private static BurnProject Project(int initialSilence, params (long Frames, int Pause)[] tracks)
    {
        var p = new BurnProject { InitialSilenceSectors = initialSilence };
        var i = 0;
        foreach (var (frames, pause) in tracks)
        {
            p.Tracks.Add(new TrackItem { SourcePath = $"t{++i}.wav", SourceFrames = frames, PauseBeforeSectors = pause });
        }
        return p;
    }

    [Fact]
    public void Build_ThreeTracksNoPauses_Track1Index0AtMinus150()
    {
        var p = Project(225, (441_000, 0), (882_000, 0), (300 * F, 0));

        var l = DiscLayoutBuilder.Build(p);

        l.Tracks.Should().HaveCount(3);
        var t1 = l.Tracks[0];
        t1.Number.Should().Be(1);
        t1.Index0Lba.Should().Be(-150);
        t1.Index1Lba.Should().Be(0);
        t1.EndLba.Should().Be(975);
        t1.AudioFrameOffset.Should().Be((150 + 225) * F);

        var t2 = l.Tracks[1];
        t2.Number.Should().Be(2);
        t2.Index0Lba.Should().Be(975);
        t2.Index1Lba.Should().Be(975);
        t2.EndLba.Should().Be(2475);
        t2.AudioFrameOffset.Should().Be((150 + 975) * F);

        var t3 = l.Tracks[2];
        t3.Index0Lba.Should().Be(2475);
        t3.Index1Lba.Should().Be(2475);
        t3.EndLba.Should().Be(2775);

        l.LeadOutLba.Should().Be(2775);
        l.TotalSectors.Should().Be(2775);
    }

    [Fact]
    public void Build_TrackNotSectorAligned_PadsOnlyWithPause()
    {
        // With pause: track 1 (1000 frames) padded up to 2 sectors, then 150 sectors of index 0.
        var withPause = DiscLayoutBuilder.Build(Project(225, (1000, 0), (300 * F, 150)));
        var a1 = withPause.Tracks[0];
        var a2 = withPause.Tracks[1];
        a1.EndLba.Should().Be(227);
        a2.Index0Lba.Should().Be(227);
        a2.Index1Lba.Should().Be(377);
        a2.AudioFrameOffset.Should().Be((150 + 377) * F);
        withPause.LeadOutLba.Should().Be(677);

        // Without pause: 1000/588 = 1.70 -> boundary rounds to 2 sectors; remainder carried, audio stays contiguous.
        var noPause = DiscLayoutBuilder.Build(Project(225, (1000, 0), (300 * F, 0)));
        var b1 = noPause.Tracks[0];
        var b2 = noPause.Tracks[1];
        b1.EndLba.Should().Be(227);
        b2.Index0Lba.Should().Be(227);
        b2.Index1Lba.Should().Be(227);
        b2.AudioFrameOffset.Should().Be((150 + 225) * F + 1000);
        // cumulative from image start: 375 + 1.70 + 300 = 676.70 sectors -> last track padded (ceil) to 677 -> LBA 527
        noPause.LeadOutLba.Should().Be(527);
    }

    [Fact]
    public void Build_NoPause_RoundsBoundaryDownWhenUnderHalfSector()
    {
        // 650/588 = 1.105 -> 1 sector without pause, 2 sectors (ceil) with pause.
        var noPause = DiscLayoutBuilder.Build(Project(0, (650, 0), (300 * F, 0)));
        noPause.Tracks[0].EndLba.Should().Be(1);
        noPause.Tracks[1].Index1Lba.Should().Be(1);
        noPause.Tracks[1].AudioFrameOffset.Should().Be(150 * F + 650);

        var withPause = DiscLayoutBuilder.Build(Project(0, (650, 0), (300 * F, 75)));
        withPause.Tracks[0].EndLba.Should().Be(2);
        withPause.Tracks[1].Index0Lba.Should().Be(2);
        withPause.Tracks[1].Index1Lba.Should().Be(77);
    }

    [Fact]
    public void Build_NoPause_MinimumOneSectorPerTrack()
    {
        var l = DiscLayoutBuilder.Build(Project(0, (100, 0), (300 * F, 0)));
        l.Tracks[0].EndLba.Should().Be(1);
        l.Tracks[1].Index1Lba.Should().Be(1);
    }

    [Fact]
    public void Build_PauseOnTrack1_IsIgnored()
    {
        var l = DiscLayoutBuilder.Build(Project(0, (441_000, 500)));
        l.Tracks[0].Index0Lba.Should().Be(-150);
        l.Tracks[0].Index1Lba.Should().Be(0);
        l.LeadOutLba.Should().Be(750);
    }

    [Fact]
    public void Build_InitialSilenceZero_Index1StartsAt0_NoExtraSectors()
    {
        var l = DiscLayoutBuilder.Build(Project(0, (441_000, 0)));

        var t1 = l.Tracks[0];
        t1.Index0Lba.Should().Be(-150);
        t1.Index1Lba.Should().Be(0);
        t1.EndLba.Should().Be(750);
        t1.AudioFrameOffset.Should().Be(150 * F);
        l.LeadOutLba.Should().Be(750);
    }

    [Fact]
    public void Build_MapsMcnAndIsrc()
    {
        var p = Project(225, (441_000, 0), (441_000, 0));
        p.Disc.Values[CdTextField.UpcEan] = "0123456789012";
        p.Tracks[0].Own[CdTextField.Isrc] = "USABC2400001";

        var l = DiscLayoutBuilder.Build(p);

        l.Mcn.Should().Be("0123456789012");
        l.Tracks[0].Isrc.Should().Be("USABC2400001");
        l.Tracks[1].Isrc.Should().BeNull();
    }

    [Theory]
    [InlineData("012345678905", "0012345678905")] // UPC-A → EAN-13
    [InlineData("8 412345 678905", "8412345678905")]
    [InlineData("12345", null)] // invalid: not burned
    [InlineData("84123456789AB", null)]
    public void Build_McnNormalizedOrDropped(string upc, string? mcn)
    {
        var p = Project(225, (441_000, 0));
        p.Disc.Values[CdTextField.UpcEan] = upc;

        DiscLayoutBuilder.Build(p).Mcn.Should().Be(mcn);
    }

    [Theory]
    [InlineData("us-abc-24-00001", "USABC2400001")]
    [InlineData("US-ABC-24-0001", null)] // 11 characters: not burned
    [InlineData("1SABC2400001", null)]
    public void Build_IsrcNormalizedOrDropped(string isrc, string? expected)
    {
        var p = Project(225, (441_000, 0));
        p.Tracks[0].Own[CdTextField.Isrc] = isrc;

        DiscLayoutBuilder.Build(p).Tracks[0].Isrc.Should().Be(expected);
    }

    [Fact]
    public void Build_EmptyUpcEan_McnNull()
    {
        var p = Project(225, (441_000, 0));
        p.Disc.Values[CdTextField.UpcEan] = "";

        DiscLayoutBuilder.Build(p).Mcn.Should().BeNull();
    }

    [Fact]
    public void Validate_100Tracks_ReturnsTooManyTracks()
    {
        var tracks = Enumerable.Range(0, 100).Select(_ => (300 * F, 0)).ToArray();
        var l = DiscLayoutBuilder.Build(Project(225, tracks));

        LayoutValidation.Validate(l, 359_843).Should().ContainSingle()
            .Which.Should().Be(new LayoutIssue(LayoutIssueKind.TooManyTracks, null));
    }

    [Fact]
    public void Validate_99Tracks_NoIssues()
    {
        var tracks = Enumerable.Range(0, 99).Select(_ => (300 * F, 0)).ToArray();
        var l = DiscLayoutBuilder.Build(Project(0, tracks));

        LayoutValidation.Validate(l, 359_843).Should().BeEmpty();
    }

    [Fact]
    public void Validate_TrackUnder300Sectors_ReturnsTrackTooShort()
    {
        var l = DiscLayoutBuilder.Build(Project(0, (300 * F, 0), (299 * F, 0), (300 * F, 0)));

        LayoutValidation.Validate(l, 359_843).Should().ContainSingle()
            .Which.Should().Be(new LayoutIssue(LayoutIssueKind.TrackTooShort, 2));
    }

    [Fact]
    public void Validate_LeadOutBeyondCapacity_ReturnsOverCapacity()
    {
        var l = DiscLayoutBuilder.Build(Project(0, (359_844 * F, 0)));
        l.LeadOutLba.Should().Be(359_844);

        LayoutValidation.Validate(l, 359_843).Should().ContainSingle()
            .Which.Should().Be(new LayoutIssue(LayoutIssueKind.OverCapacity, null));

        var fits = DiscLayoutBuilder.Build(Project(0, (359_843 * F, 0)));
        LayoutValidation.Validate(fits, 359_843).Should().BeEmpty();
    }
}
