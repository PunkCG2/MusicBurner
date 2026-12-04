using MusicBurner.Optical.Burn;

namespace MusicBurner.Optical.Tests;

/// <summary>Page 05h built from the real GU90N MODE SENSE capture (tests/fixtures/gu90n/blank-cdr/mode-sense-page05).</summary>
public class WriteParametersPageTests
{
    // Page 05h as returned by the GU90N (after the 8-byte mode parameter header): length 32h, TAO defaults.
    private const string Gu90nPage05 =
        "053241C40A1000000000000000200096000000000000000000000000000000000000000000000000000000000000000000000000";

    private static byte[] Gu90n() => FakeTransport.Hex(Gu90nPage05);

    private static byte[] Build(byte[] current, bool testWrite = false, bool bufe = true) =>
        SaoBurner.WriteParametersPage(current, new BurnOptions(24, testWrite, bufe));

    [Fact]
    public void Gu90nPage_KeepsLengthAndSetsSao()
    {
        var page = Build(Gu90n(), testWrite: true);

        page.Should().HaveCount(0x34);
        page[0].Should().Be(0x05);
        page[1].Should().Be(0x32);
        page[2].Should().Be(0x52, "BUFE | TestWrite | SAO");
        page[3].Should().Be(0x00);
        page[4].Should().Be(0x00);
        page[8].Should().Be(0x00);
    }

    [Fact]
    public void Gu90nPage_ClearsHostApplicationCode()
    {
        var current = Gu90n();
        current[7] = 0x3F;

        Build(current)[7].Should().Be(0x00, "byte 7 = host application code, 0 for CD-DA");
    }

    [Fact]
    public void Gu90nPage_ForcesAudioPauseLength150()
    {
        var current = Gu90n();
        current[14] = 0x12;
        current[15] = 0x34;

        var page = Build(current);

        page[14].Should().Be(0x00);
        page[15].Should().Be(150, "audio pause length 150 (cdrecord forces it: some LG defaults are illegal)");
    }

    [Fact]
    public void Gu90nPage_ClearsStaleMcnAndIsrc()
    {
        var current = Gu90n();
        current[16] = 0x80; // MCVAL
        current[20] = (byte)'1';
        current[32] = 0x80; // TCVAL
        current[40] = (byte)'X';
        current[47] = 0x55;

        var page = Build(current);

        page.AsSpan(16, 32).ToArray().Should().OnlyContain(b => b == 0, "MCN/ISRC go via the cue sheet");
    }

    [Fact]
    public void Gu90nPage_LeavesPacketSizeAndSubheaderAlone()
    {
        var current = Gu90n();
        current[48] = 0x11;
        current[51] = 0x22;

        var page = Build(current);

        page[13].Should().Be(0x20, "packet size bytes 10–13 untouched");
        page[48].Should().Be(0x11);
        page[51].Should().Be(0x22);
    }

    [Fact]
    public void ShortPage_OnlyTouchesBytesItHas()
    {
        var current = Gu90n().AsSpan(0, 15).ToArray();
        current[1] = 0x0D;
        current[7] = 0x3F;
        current[14] = 0x77;

        var page = Build(current);

        page.Should().HaveCount(15);
        page[7].Should().Be(0x00);
        page[14].Should().Be(0x77, "the pause length is only written when both bytes 14–15 are present");
    }

    [Fact]
    public void Page16To47Bytes_ClearsNothingBeyondPause()
    {
        var current = Gu90n().AsSpan(0, 40).ToArray();
        current[20] = 0x99;

        var page = Build(current);

        page[15].Should().Be(150);
        page[20].Should().Be(0x99, "MCN/ISRC are cleared only when the whole 16–47 range is present");
    }
}
