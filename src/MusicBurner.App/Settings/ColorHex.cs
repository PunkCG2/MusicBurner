using System.Globalization;

namespace MusicBurner.App.Settings;

/// <summary>Parses and formats <c>#RRGGBB</c> colors without depending on Avalonia (testable view models).</summary>
public static class ColorHex
{
    /// <summary>Parses <c>#RRGGBB</c> or <c>RRGGBB</c> (case-insensitive) into an RGB triple.</summary>
    public static bool TryParse(string? text, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return false;
        rgb = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Normalizes to upper-case <c>#RRGGBB</c>, or null if invalid.</summary>
    public static string? Normalize(string? text) =>
        TryParse(text, out var c) ? Format(c.R, c.G, c.B) : null;

    /// <summary>Formats an RGB triple as <c>#RRGGBB</c>.</summary>
    public static string Format(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}
