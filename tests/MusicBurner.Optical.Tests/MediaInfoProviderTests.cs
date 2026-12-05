using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

// Fixture "blank-cdr" is synthetic (SyntheticDrive) until the gu90n captures land.
public class MediaInfoProviderTests
{
    private static MediaInfo Query(FakeTransport t) => new MediaInfoProvider { Delay = _ => { } }.Query(t);

    [Fact]
    public void MediaInfo_BlankCdr_ReportsBlankCdRCdTextCapable()
    {
        // Feature 002Eh byte 4 = 6Fh: BUF, SAO, Raw, Test Write, CD-RW and R-W (MMC-6 CD Mastering feature).
        var info = Query(SyntheticDrive.BlankCdr());

        info.Kind.Should().Be(MediaKind.CdR);
        info.State.Should().Be(MediaState.Blank);
        info.CdTextCapable.Should().BeTrue();
        info.TestWriteCapable.Should().BeTrue();
        info.BufeCapable.Should().BeTrue();
    }

    [Fact]
    public void MediaInfo_BlankCdr_CapacityFromAtipLastLeadOut()
    {
        // READ DISC INFORMATION bytes 20–23: Last Possible Lead-out Start Address (MSF for CD).
        var info = Query(SyntheticDrive.BlankCdr());

        info.LastLeadOutLba.Should().Be(SyntheticDrive.LeadOutLba);
        info.LastLeadOutLba.Should().BeInRange(359_843 - 1000, 359_843 + 1000);
        info.LeadInStartLba.Should().Be(SyntheticDrive.LeadInLba);
    }

    [Fact]
    public void MediaInfo_WriteSpeeds_RoundedToX()
    {
        var info = Query(SyntheticDrive.BlankCdr());

        info.WriteSpeedsX.Should().Equal(24, 16, 10);
    }

    [Fact]
    public void MediaInfo_WriteSpeeds_FallBackToModePage2A()
    {
        // MMC-6 page 2Ah (CD/DVD Capabilities): bytes 30–31 = number of write speed descriptors, 4-byte descriptors
        // from byte 32 with the write speed (kB/s) in bytes 2–3.
        var page = new byte[32 + 8];
        page[0] = 0x2A;
        page[1] = (byte)(page.Length - 2);
        page[31] = 2;
        page[32 + 2] = 4234 >> 8;
        page[32 + 3] = 4234 & 0xFF;
        page[36 + 2] = 1764 >> 8;
        page[36 + 3] = 1764 & 0xFF;
        var sense = new byte[8 + page.Length];
        sense[1] = (byte)(sense.Length - 2);
        page.CopyTo(sense, 8);
        var t = SyntheticDrive.BlankCdr();
        t.On(0xAC, FakeResponse.Check(5, 0x20, 0));
        t.On(c => c[0] == 0x5A && (c[2] & 0x3F) == 0x2A, _ => FakeResponse.Data(sense));

        Query(t).WriteSpeedsX.Should().Equal(24, 10);
    }

    [Fact]
    public void MediaInfo_EmptyTray_ReturnsKindNone()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x00, FakeResponse.Check(2, 0x3A, 0x01));

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.None);
        info.State.Should().Be(MediaState.None);
        info.WriteSpeedsX.Should().BeEmpty();
    }

    [Fact]
    public void MediaInfo_CdRwClosed_ReportsKindAndState()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x46, SyntheticDrive.Configuration(0x000A));
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2, erasable: true));

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.CdRw);
        info.State.Should().Be(MediaState.Closed);
    }

    [Fact]
    public void MediaInfo_NoSaoOrRw_NotCdTextCapable()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x46, SyntheticDrive.Configuration(0x0009, masteringFlags: 0x5E)); // SAO without R-W

        var info = Query(t);

        info.CdTextCapable.Should().BeFalse();
        info.BufeCapable.Should().BeTrue();
    }

    [Fact]
    public void MediaInfo_OtherProfile_ReportsOther()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x46, SyntheticDrive.Configuration(0x0011)); // DVD-R

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.Other);
        info.LeadInStartLba.Should().Be(0, "CD MSF fields are not parsed for non-CD media");
        info.LastLeadOutLba.Should().Be(0);
        info.WriteSpeedsX.Should().BeEmpty();
        info.CdTextCapable.Should().BeFalse();
        t.CallsOf(0x43).Should().BeEmpty();
        t.CallsOf(0x55).Should().BeEmpty();
    }

    [Fact]
    public void MediaInfo_BecomingReady_WaitsThenQueries()
    {
        var t = SyntheticDrive.BlankCdr();
        t.Once(c => c[0] == 0x00, FakeResponse.Check(2, 0x04, 0x01));

        Query(t).Kind.Should().Be(MediaKind.CdR);
        t.CallsOf(0x00).Should().HaveCount(2);
    }

    [Fact]
    public void MediaInfo_CdTextProbe_AcceptedSaoThenRestoresPage()
    {
        // Spec §9.1: CD-Text also requires MODE SELECT of page 05h with Write Type = SAO to be accepted.
        var t = SyntheticDrive.BlankCdr();

        Query(t).CdTextCapable.Should().BeTrue();

        var selects = t.CallsOf(0x55);
        selects.Should().HaveCount(2);
        (selects[0].DataOut[8 + 2] & 0x0F).Should().Be(0x02, "the probe selects SAO");
        var original = SyntheticDrive.ModeSenseWriteParameters().AsSpan(8).ToArray();
        original[0] &= 0x3F;
        selects[1].DataOut.AsSpan(8).ToArray().Should().Equal(original, "the original page is restored");
    }

    [Fact]
    public void MediaInfo_CdTextProbe_DoesNotReadPage05Back()
    {
        var t = SyntheticDrive.BlankCdr();

        Query(t);

        t.CallsOf(0x5A).Count(c => (c.Cdb[2] & 0x3F) == 0x05).Should().Be(1, "only the burner verifies the page");
        t.CallsOf(0x55).Should().HaveCount(2);
    }

    [Fact]
    public void MediaInfo_CdTextProbe_RejectedSao_NotCdTextCapable()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x55, FakeResponse.Check(5, 0x26, 0x00));

        var info = Query(t);

        info.CdTextCapable.Should().BeFalse();
        info.Kind.Should().Be(MediaKind.CdR);
        t.CallsOf(0x55).Should().ContainSingle("nothing to restore after a rejected probe");
    }

    [Fact]
    public void MediaInfo_CdTextProbe_CachedPerMedium()
    {
        var t = SyntheticDrive.BlankCdr();
        var provider = new MediaInfoProvider { Delay = _ => { } };

        provider.Query(t).CdTextCapable.Should().BeTrue();
        var selects = t.CallsOf(0x55).Count;
        provider.Query(t).CdTextCapable.Should().BeTrue();

        t.CallsOf(0x55).Should().HaveCount(selects, "the same blank disc is never probed twice");
    }

    [Fact]
    public void MediaInfo_CdTextProbe_NewMediumIsProbedAgain()
    {
        var t = SyntheticDrive.BlankCdr();
        var provider = new MediaInfoProvider { Delay = _ => { } };
        provider.Query(t);
        var atip = SyntheticDrive.Atip();
        atip[10] = 0x10; // different lead-in start: another disc
        t.On(c => c[0] == 0x43, _ => FakeResponse.Data(atip));

        provider.Query(t);

        t.CallsOf(0x55).Should().HaveCount(4);
    }

    [Fact]
    public void MediaInfo_ProbeDisabled_SendsNoModeSelect()
    {
        var t = SyntheticDrive.BlankCdr();

        new MediaInfoProvider(probeCdText: false) { Delay = _ => { } }.Query(t).CdTextCapable.Should().BeFalse();
        t.CallsOf(0x55).Should().BeEmpty();
    }

    [Fact]
    public void MediaInfo_CdTextProbe_SendsSamePageAsBurner()
    {
        var t = SyntheticDrive.BlankCdr();

        Query(t);

        var original = SyntheticDrive.ModeSenseWriteParameters().AsSpan(8).ToArray();
        var burnerPage = MusicBurner.Optical.Burn.SaoBurner.WriteParametersPage(original, new BurnOptions(0, false, false));
        t.CallsOf(0x55)[0].DataOut.AsSpan(8).ToArray().Should().Equal(burnerPage);
    }

    [Fact]
    public void MediaInfo_CdTextProbe_RoundedParameter_NotAcceptedAndRestored()
    {
        // SPC-4: RECOVERED ERROR / 37h ROUNDED PARAMETER — the drive changed the requested values.
        var t = SyntheticDrive.BlankCdr();
        t.Once(c => c[0] == 0x55, FakeResponse.Recovered(0x37, 0x00));

        Query(t).CdTextCapable.Should().BeFalse();
        t.CallsOf(0x55).Should().HaveCount(2, "the original page is restored");
    }

    [Fact]
    public void MediaInfo_CdTextProbe_TransportThrows_StillRestores()
    {
        var t = SyntheticDrive.BlankCdr();
        var selects = 0;
        t.ThrowWhen(c => c.Opcode == 0x55 && ++selects == 1, () => new IOException("bridge reset"));

        var act = () => Query(t);

        act.Should().Throw<IOException>();
        t.CallsOf(0x55).Should().HaveCount(2, "the restore runs in a finally");
    }

    [Fact]
    public void MediaInfo_NonBlankDisc_NoProbe()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2));

        Query(t).CdTextCapable.Should().BeFalse();
        t.CallsOf(0x55).Should().BeEmpty();
    }

    /// <summary>tests/fixtures/synthetic/&lt;set&gt; found by walking up from the test binaries.</summary>
    private static string SyntheticFixture(string set)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "tests", "fixtures", "synthetic", set);
            if (Directory.Exists(candidate)) return candidate;
        }

        throw new DirectoryNotFoundException($"tests/fixtures/synthetic/{set}");
    }

    [Fact]
    public void MediaInfo_Profile0008WithAudioToc_ClosedAudioDisc()
    {
        // A finalized audio CD-R that the drive reports as CD-ROM (profile 0008h): closed, TOC length 31:33.
        var t = FakeTransport.FromDirectory(SyntheticFixture("closed-audio-0008"));

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.CdRom);
        info.State.Should().Be(MediaState.Closed);
        info.TocLeadOutLba.Should().Be(((31 * 60) + 33) * 75);
        info.ClosedAudio.Should().BeTrue();
        info.CdTextCapable.Should().BeFalse();
        info.WriteSpeedsX.Should().BeEmpty();
        t.CallsOf(0x55).Should().BeEmpty("a closed disc is never probed");
    }

    [Fact]
    public void MediaInfo_Profile0008DataOnly_IsOther()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x46, SyntheticDrive.Configuration(0x0008));
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2));
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Data(SyntheticDrive.Toc(1000, data: true)));

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.Other);
        info.ClosedAudio.Should().BeFalse();
    }

    [Fact]
    public void MediaInfo_Profile0008TocUnreadable_IsOther()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x46, SyntheticDrive.Configuration(0x0008));
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2));
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Check(5, 0x24, 0));

        Query(t).Kind.Should().Be(MediaKind.Other);
    }

    [Fact]
    public void MediaInfo_ClosedCdrWithAudioToc_ReportsTocLength()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2));
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Data(SyntheticDrive.Toc(141_975)));

        var info = Query(t);

        info.Kind.Should().Be(MediaKind.CdR);
        info.State.Should().Be(MediaState.Closed);
        info.TocLeadOutLba.Should().Be(141_975);
        info.ClosedAudio.Should().BeTrue();
    }

    [Fact]
    public void MediaInfo_BlankCdr_DoesNotReadToc()
    {
        var t = SyntheticDrive.BlankCdr();

        Query(t).TocLeadOutLba.Should().Be(0);
        t.CallsOf(0x43).Where(c => (c.Cdb[2] & 0x0F) == 0).Should().BeEmpty();
    }

    [Fact]
    public void MediaInfo_UnitAttention_RetriesTestUnitReady()
    {
        var t = SyntheticDrive.BlankCdr();
        t.Once(c => c[0] == 0x00, FakeResponse.Check(6, 0x28, 0));

        Query(t).Kind.Should().Be(MediaKind.CdR);
        t.CallsOf(0x00).Should().HaveCount(2);
    }
}
