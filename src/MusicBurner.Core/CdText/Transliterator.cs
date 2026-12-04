using System.Globalization;
using System.Text;

namespace MusicBurner.Core.CdText;

/// <summary>
/// Fits text into the CD-Text character set (spec §7.2): ISO-8859-1, or 7-bit ASCII when
/// "ASCII only" is selected. Characters outside the set are transliterated ("ō" → "o");
/// what cannot be transliterated becomes '?'. Control characters become a space, because
/// 0x00 terminates a CD-Text string and 0x09 (TAB) means "same as previous track".
/// </summary>
public static class Transliterator
{
    // Characters without a useful Unicode decomposition. Applied before the charset check
    // only when the character does not already fit.
    private static readonly Dictionary<char, string> Special = new()
    {
        ['Æ'] = "AE", ['æ'] = "ae", ['Œ'] = "OE", ['œ'] = "oe", ['ß'] = "ss",
        ['Ø'] = "O", ['ø'] = "o", ['Đ'] = "D", ['đ'] = "d", ['Ð'] = "D", ['ð'] = "d",
        ['Þ'] = "Th", ['þ'] = "th", ['Ł'] = "L", ['ł'] = "l", ['ı'] = "i", ['Ħ'] = "H", ['ħ'] = "h",
        ['‘'] = "'", ['’'] = "'", ['‚'] = "'", ['‛'] = "'", ['′'] = "'",
        ['“'] = "\"", ['”'] = "\"", ['„'] = "\"", ['«'] = "\"", ['»'] = "\"", ['″'] = "\"",
        ['–'] = "-", ['—'] = "-", ['‐'] = "-", ['‑'] = "-", ['−'] = "-",
        ['…'] = "...", ['•'] = "*", ['·'] = ".", ['€'] = "EUR", ['™'] = "TM",
        ['©'] = "(C)", ['®'] = "(R)", ['¿'] = "?", ['¡'] = "!", ['°'] = "o",
        ['×'] = "x", ['÷'] = "/", ['¼'] = "1/4", ['½'] = "1/2", ['¾'] = "3/4",
        ['¹'] = "1", ['²'] = "2", ['³'] = "3", ['ª'] = "a", ['º'] = "o",
        [' '] = " ",
    };

    /// <summary>
    /// Converts <paramref name="s"/> to the chosen character set.
    /// <c>changed</c> is true if any character had to be replaced.
    /// </summary>
    public static (string text, bool changed) ToCharset(string s, bool asciiOnly)
    {
        ArgumentNullException.ThrowIfNull(s);
        int max = asciiOnly ? 0x7F : 0xFF;
        var sb = new StringBuilder(s.Length);

        foreach (Rune rune in s.EnumerateRunes())
        {
            AppendRune(sb, rune, max);
        }

        string result = sb.ToString();
        return (result, !string.Equals(result, s, StringComparison.Ordinal));
    }

    private static bool Fits(int value, int max) =>
        value <= max && value >= 0x20 && !(value >= 0x7F && value <= 0x9F);

    private static void AppendRune(StringBuilder sb, Rune rune, int max)
    {
        int v = rune.Value;
        if (Fits(v, max))
        {
            sb.Append((char)v);
            return;
        }

        if (v < 0x20 || (v >= 0x7F && v <= 0x9F))
        {
            sb.Append(' ');
            return;
        }

        if (rune.IsBmp && Special.TryGetValue((char)v, out var mapped))
        {
            // Every replacement string is plain ASCII, so it fits either charset.
            sb.Append(mapped);
            return;
        }

        // Compatibility decomposition (NFKD): keep the base characters that fit, drop combining marks.
        string decomposed = rune.ToString().Normalize(NormalizationForm.FormKD);
        var kept = new StringBuilder();
        bool ok = decomposed.Length > 0;
        foreach (Rune part in decomposed.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(part);
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (Fits(part.Value, max))
            {
                kept.Append((char)part.Value);
            }
            else if (part.IsBmp && Special.TryGetValue((char)part.Value, out var m))
            {
                kept.Append(m);
            }
            else
            {
                ok = false;
                break;
            }
        }

        if (ok && kept.Length > 0)
        {
            sb.Append(kept);
        }
        else
        {
            sb.Append('?');
        }
    }
}
