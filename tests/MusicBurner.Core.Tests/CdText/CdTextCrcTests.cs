using MusicBurner.Core.CdText;

namespace MusicBurner.Core.Tests.CdText;

public class CdTextCrcTests
{
    /// <summary>
    /// Reference packs with known-good CRCs, all copied from libburn doc/cdtext.txt
    /// (https://dev.lovelyhq.com/libburnia/libburn/raw/branch/master/doc/cdtext.txt):
    /// the first is pack 0 of the NIGHTCATS.CUE example ("80 00 00 00 Joyful Night" → F0 F7);
    /// the 0x8F/0x88/0x89 packs come from the "Format of a CD-TEXT packs array" section
    /// (Sony example). No reference vector exists for the brief's "Noches de r" pack, so
    /// libburn's title pack (same 0x80 track-0 layout) is used instead.
    /// </summary>
    [Theory]
    [InlineData("80 00 00 00 4A 6F 79 66 75 6C 20 4E 69 67 68 74 F0 F7")]
    [InlineData("81 02 08 0F 73 00 4D 69 61 20 4B 69 74 74 65 6E 30 C9")]
    [InlineData("8F 00 2A 00 01 01 03 00 06 05 04 05 07 06 01 02 48 65")]
    [InlineData("8F 01 2B 00 00 00 00 00 00 00 06 03 2C 00 00 00 C0 20")]
    [InlineData("8F 02 2C 00 00 00 00 00 09 00 00 00 00 00 00 00 11 45")]
    [InlineData("88 00 23 00 01 0E 00 3F 02 12 00 00 00 00 00 00 12 00")]
    [InlineData("89 01 28 00 01 04 00 00 00 00 02 29 30 02 34 3A F3 0C")]
    public void Crc_KnownPack_MatchesReference(string hex)
    {
        var pack = CdTextTestData.Hex(hex);
        ushort expected = (ushort)((pack[16] << 8) | pack[17]);

        CdTextCrc.Compute(pack.AsSpan(0, 16)).Should().Be(expected);
        CdTextCrc.IsValid(pack).Should().BeTrue();
    }

    [Fact]
    public void Crc_AllNightcatsPacks_MatchReference()
    {
        foreach (var hex in CdTextTestData.NightcatsPacks)
        {
            var pack = CdTextTestData.Hex(hex);
            CdTextCrc.Compute(pack.AsSpan(0, 16)).Should().Be((ushort)((pack[16] << 8) | pack[17]), hex);
        }
    }

    [Fact]
    public void Crc_CorruptedPack_IsInvalid()
    {
        var pack = CdTextTestData.Hex(CdTextTestData.NightcatsPacks[0]);
        pack[5] ^= 0x01;

        CdTextCrc.IsValid(pack).Should().BeFalse();
    }
}
