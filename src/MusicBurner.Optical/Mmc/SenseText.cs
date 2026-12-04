using System.Globalization;
using System.Resources;

[assembly: NeutralResourcesLanguage("es")]

namespace MusicBurner.Optical.Mmc;

/// <summary>Human-readable descriptions of SCSI sense data (Spanish by default, English via the "en" resources).</summary>
public static class SenseText
{
    private static readonly ResourceManager Resources =
        new("MusicBurner.Optical.Resources.SenseText", typeof(SenseText).Assembly);

    /// <summary>
    /// Describes <paramref name="sense"/> in <paramref name="culture"/> (default: current UI culture). Looks up the
    /// most specific text (ASC+ASCQ, then ASC, then sense key) and appends the codes as "SK/ASC/ASCQ".
    /// </summary>
    public static string Describe(MmcSense sense, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var text = Lookup($"Asc_{sense.Asc:X2}_{sense.Ascq:X2}", culture)
                   ?? (sense.Asc != 0 ? Lookup($"Asc_{sense.Asc:X2}", culture) : null)
                   ?? Lookup($"Key_{sense.Key:X}", culture)
                   ?? Lookup("Key_Other", culture)
                   ?? "Drive error";
        var codes = $"{sense.Key:X2}/{sense.Asc:X2}/{sense.Ascq:X2}";
        var format = Lookup("Format", culture) ?? "{0} ({1})";
        return string.Format(culture, format, text, codes);
    }

    private static string? Lookup(string key, CultureInfo culture) => Resources.GetString(key, culture);
}
