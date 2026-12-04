using MusicBurner.Core.CdText;

namespace MusicBurner.Core.Tests.CdText;

public class TransliteratorTests
{
    [Fact]
    public void Transliterate_Macron_ReturnsChanged()
    {
        Transliterator.ToCharset("ō", asciiOnly: false).Should().Be(("o", true));
        Transliterator.ToCharset("ō", asciiOnly: true).Should().Be(("o", true));
    }

    [Theory]
    [InlineData("Ríos", false, "Ríos", false)]
    [InlineData("Ríos", true, "Rios", true)]
    [InlineData("Ñandú", true, "Nandu", true)]
    [InlineData("Straße", true, "Strasse", true)]
    [InlineData("Œuvre – “x”", false, "OEuvre - \"x\"", true)]
    [InlineData("Łódź", false, "Lódz", true)]
    [InlineData("Plain", true, "Plain", false)]
    [InlineData("a\tb", false, "a b", true)]
    [InlineData("日本", false, "??", true)]
    [InlineData("", true, "", false)]
    public void Transliterate_Cases(string input, bool asciiOnly, string expected, bool changed)
    {
        Transliterator.ToCharset(input, asciiOnly).Should().Be((expected, changed));
    }

    [Fact]
    public void Transliterate_Emoji_IsSingleQuestionMark()
    {
        Transliterator.ToCharset("a😀b", asciiOnly: false).Should().Be(("a?b", true));
    }
}
