namespace MusicBurner.App.Services;

/// <summary>Format checks for the Red Book codes edited in the table and the album header.</summary>
public static class CodeValidation
{
    /// <summary>
    /// ISRC: <c>CC-XXX-YY-NNNNN</c> (country, registrant, year, designation). Hyphens and spaces are removed
    /// and letters upper-cased; the result must be 12 characters: 2 letters, 3 alphanumerics, 7 digits.
    /// </summary>
    /// <returns>True with the 12-character form if <paramref name="value"/> is a valid ISRC.</returns>
    public static bool TryNormalizeIsrc(string? value, out string normalized)
    {
        normalized = Strip(value).ToUpperInvariant();
        if (normalized.Length != 12) return false;
        for (var i = 0; i < 12; i++)
        {
            var c = normalized[i];
            var ok = i switch
            {
                < 2 => char.IsAsciiLetterUpper(c),
                < 5 => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c),
                _ => char.IsAsciiDigit(c),
            };
            if (!ok) return false;
        }

        return true;
    }

    /// <summary>UPC/EAN (disc MCN): 12 (UPC-A) or 13 (EAN-13) digits once spaces and hyphens are removed.</summary>
    /// <returns>True with the digits-only form if <paramref name="value"/> is valid.</returns>
    public static bool TryNormalizeUpc(string? value, out string normalized)
    {
        normalized = Strip(value);
        return normalized.Length is 12 or 13 && normalized.All(char.IsAsciiDigit);
    }

    private static string Strip(string? value) =>
        new((value ?? "").Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray());
}
