using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using MusicBurner.App.Settings;

namespace MusicBurner.App.Themes;

/// <summary>
/// Applies <see cref="AppSettings"/> appearance to the application: theme variant (HifiDark/HifiLight
/// dictionaries) plus the LCD and accent brush families derived from the two user colors (spec §6.5).
/// The LCD looks the same in both themes.
/// </summary>
public static class ThemeManager
{
    /// <summary>Applies theme and colors to <paramref name="app"/>'s resources.</summary>
    public static void Apply(Application app, AppSettings settings)
    {
        app.RequestedThemeVariant = settings.Theme == AppTheme.Light ? ThemeVariant.Light : ThemeVariant.Dark;

        var lcd = Parse(settings.LcdColor, AppSettings.DefaultLcdColor);
        var accent = Parse(settings.AccentColor, AppSettings.DefaultAccentColor);
        var r = app.Resources;

        // LCD family (factors reproduce the hifi-v3 mockup for #FF3B2F).
        r["LcdColor"] = lcd;
        r["LcdBrush"] = Solid(Mix(lcd, Colors.White, 0.06));
        r["LcdBackgroundBrush"] = Solid(Scale(lcd, 0.09));
        r["LcdDimBrush"] = Solid(Scale(lcd, 0.56));
        r["LcdLabelBrush"] = Solid(Scale(lcd, 0.75));
        r["LcdGhostBrush"] = Solid(Scale(lcd, 0.15));
        r["LcdTrackBrush"] = Solid(Scale(lcd, 0.165));
        r["LcdTrackBorderBrush"] = Solid(Scale(lcd, 0.29));
        r["LcdFillBrush"] = Solid(lcd);
        r["LcdHighlightBrush"] = Solid(Mix(lcd, Colors.White, 0.78));
        r["LcdAlertBrush"] = Solid(Mix(lcd, Colors.White, 0.6));
        r["LcdGlowColor"] = Color.FromArgb(0x99, lcd.R, lcd.G, lcd.B);

        // Accent family: REC button, selection marker, Fluent controls.
        r["AccentColor"] = accent;
        r["AccentBrush"] = Solid(accent);
        r["AccentLightBrush"] = Solid(Lift(accent));
        r["AccentDarkBrush"] = Solid(Scale(accent, 0.77));
        r["AccentBorderBrush"] = Solid(Scale(accent, 0.45));
        r["AccentGlowColor"] = Color.FromArgb(0x55, accent.R, accent.G, accent.B);
        r["RecGlowShadow"] = new BoxShadows(new BoxShadow { Blur = 8, Color = Color.FromArgb(0x55, accent.R, accent.G, accent.B) });
        r["RecGlowHoverShadow"] = new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb(0x88, accent.R, accent.G, accent.B) });
        r["RecBackgroundBrush"] = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Lift(accent), 0), new GradientStop(Scale(accent, 0.77), 1) },
        };
        r["SystemAccentColor"] = accent;
        r["SystemAccentColorLight1"] = Lift(accent);
        r["SystemAccentColorDark1"] = Scale(accent, 0.85);
    }

    private static Color Parse(string hex, string fallback) =>
        Color.TryParse(ColorHex.Normalize(hex) ?? fallback, out var c) ? c : Color.Parse(fallback);

    private static SolidColorBrush Solid(Color c) => new(c);

    private static Color Scale(Color c, double f) =>
        Color.FromRgb(Clamp(c.R * f), Clamp(c.G * f), Clamp(c.B * f));

    private static Color Mix(Color c, Color with, double t) =>
        Color.FromRgb(Clamp(c.R + ((with.R - c.R) * t)), Clamp(c.G + ((with.G - c.G) * t)), Clamp(c.B + ((with.B - c.B) * t)));

    /// <summary>Brighter variant (#D4281C → #FF4031, the mockup's REC highlight).</summary>
    private static Color Lift(Color c) =>
        Color.FromRgb(Clamp((c.R * 1.2) + 16), Clamp((c.G * 1.2) + 16), Clamp((c.B * 1.2) + 16));

    private static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}
