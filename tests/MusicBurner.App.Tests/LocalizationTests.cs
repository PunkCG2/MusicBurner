using System.Collections;
using System.Globalization;
using System.Resources;
using MusicBurner.App.Localization;

namespace MusicBurner.App.Tests;

public sealed class LocalizationTests
{
    private static Dictionary<string, string> Strings(string culture)
    {
        var set = Localizer.ResourceManager.GetResourceSet(
            culture.Length == 0 ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture),
            createIfNotExists: true, tryParents: false);
        set.Should().NotBeNull($"resources for '{culture}' must exist");
        return set!.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [Fact]
    public void AllResxKeys_ExistInBothLanguages()
    {
        var en = Strings("");
        var es = Strings("es");

        en.Keys.Should().BeEquivalentTo(es.Keys);
        en.Values.Concat(es.Values).Should().NotContain(v => string.IsNullOrWhiteSpace(v));
    }

    [Fact]
    public void FormatStrings_HaveSamePlaceholdersInBothLanguages()
    {
        var en = Strings("");
        var es = Strings("es");
        static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex
            .Matches(s, @"\{(\d+)").Select(m => m.Groups[1].Value).Distinct().Order());

        foreach (var (key, value) in en)
            Holes(es[key]).Should().Be(Holes(value), $"key {key}");
    }

    [Theory]
    [InlineData("es", "es")]
    [InlineData("es-ES", "es")]
    [InlineData("ES-mx", "es")]
    [InlineData("en-US", "en")]
    [InlineData("fr-FR", "en")]
    [InlineData(null, "en")]
    public void Normalize_MapsCultureToUiLanguage(string? culture, string expected) =>
        Localizer.Normalize(culture).Should().Be(expected);

    [Fact]
    public void Indexer_FollowsLanguage()
    {
        var loc = Localizer.Instance;
        var previous = loc.Language;
        try
        {
            loc.Language = "es";
            loc["ThemeDark"].Should().Be("☾ Oscuro");
            loc.Language = "en";
            loc["ThemeDark"].Should().Be("☾ Dark");
            loc["NoSuchKey"].Should().Be("NoSuchKey");
        }
        finally
        {
            loc.Language = previous;
        }
    }

    [Theory]
    [InlineData("ModeRip")]
    [InlineData("CloseRippingText")]
    [InlineData("RipStopConfirmTitle")]
    [InlineData("LcdRipTrack")]
    [InlineData("LcdRipRead")]
    [InlineData("LcdRipReread")]
    [InlineData("LcdRipEncoding")]
    [InlineData("LcdRipDisc")]
    [InlineData("LcdRipEta")]
    [InlineData("RipHeaderAlbumArtist")]
    [InlineData("RipHeaderYear")]
    [InlineData("RipCompilation")]
    [InlineData("RipDiscOf")]
    [InlineData("RipSourceMusicBrainz")]
    [InlineData("RipSourceCdText")]
    [InlineData("RipSourceManual")]
    [InlineData("RipSourceNoMatch")]
    [InlineData("RipSourceOffline")]
    [InlineData("RipSourceBusy")]
    [InlineData("RipFolderNotWritable")]
    [InlineData("RipSourceDisabled")]
    [InlineData("RipSourceMatches")]
    [InlineData("RipSourceLooking")]
    [InlineData("RipChangeRelease")]
    [InlineData("RipCoverChoose")]
    [InlineData("ColStatus")]
    [InlineData("ColArtist")]
    [InlineData("RipFlacLevel")]
    [InlineData("RipMp3Vbr")]
    [InlineData("RipMp3Cbr")]
    [InlineData("RipFolderChoose")]
    [InlineData("RipLookUpAgain")]
    [InlineData("RipStop")]
    [InlineData("RipRip")]
    [InlineData("RipPickerTitle")]
    [InlineData("RipPickerNone")]
    [InlineData("RipPickerCover")]
    [InlineData("RipPickerSuggestions")]
    [InlineData("RipNoTempSpace")]
    [InlineData("RipOverwriteTitle")]
    [InlineData("RipOverwriteText")]
    public void RipModeKeys_ExistInBothLanguages(string key)
    {
        Strings("").Should().ContainKey(key);
        Strings("es").Should().ContainKey(key);
    }
}
