using MusicBurner.Core.CdText;

namespace MusicBurner.Core.Tests.CdText;

public class GenreCodesTests
{
    // Codes from libburn doc/cdtext.txt, pack type 0x87 list.
    [Theory]
    [InlineData("Rock", 0x0017)]
    [InlineData("Rock Music", 0x0017)]
    [InlineData("rock", 0x0017)]
    [InlineData("Classical", 0x0005)]
    [InlineData("Pop", 0x0014)]
    [InlineData("Hip-Hop", 0x000D)]
    [InlineData("R&B", 0x0018)]
    [InlineData("Rhythm & Blues", 0x0018)]
    [InlineData("Children's Music", 0x0004)]
    [InlineData("World", 0x001B)]
    [InlineData("Latin", 0x000F)]
    [InlineData("Jazz", 0x000E)]
    public void FromText_KnownGenre_ReturnsCode(string text, int code)
    {
        GenreCodes.FromText(text).Should().Be((ushort)code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Shoegaze")]
    public void FromText_NoMatch_ReturnsNotDefined(string? text)
    {
        GenreCodes.FromText(text).Should().Be(0x0001);
    }
}
