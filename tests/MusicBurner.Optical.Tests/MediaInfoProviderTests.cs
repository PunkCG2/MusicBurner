using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

// Fixture "blank-cdr" is synthetic (SyntheticDrive) until the gu90n captures land.
public class MediaInfoProviderTests
{
    private static MediaInfo Query(FakeTransport t) => new MediaInfoProvider().Query(t);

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

        Query(t).Kind.Should().Be(MediaKind.Other);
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
