using MusicBurner.Core.Layout;

namespace MusicBurner.App.Services;

/// <summary>
/// Format checks for the Red Book codes edited in the table and the album header. The rules live in
/// <see cref="RedBookCodes"/>, so what the UI marks invalid is exactly what the burn drops.
/// </summary>
public static class CodeValidation
{
    /// <summary>ISRC <c>CC-XXX-YY-NNNNN</c>; true with the 12-character form.</summary>
    public static bool TryNormalizeIsrc(string? value, out string normalized) => RedBookCodes.TryNormalizeIsrc(value, out normalized);

    /// <summary>UPC/EAN: 12 or 13 digits; true with the digits-only form.</summary>
    public static bool TryNormalizeUpc(string? value, out string normalized) => RedBookCodes.TryNormalizeUpc(value, out normalized);
}
