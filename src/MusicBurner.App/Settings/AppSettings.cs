using System.Globalization;
using MusicBurner.App.Localization;
using MusicBurner.Core.Model;

namespace MusicBurner.App.Settings;

/// <summary>UI theme (spec §6.5). Dark is the default.</summary>
public enum AppTheme
{
    Dark,
    Light,
}

/// <summary>
/// User options persisted in the portable <c>MusicBurner.settings.json</c> (spec §3, §6.6).
/// Defaults are the spec values; property initializers are the single source of truth for them.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Default LCD color (red).</summary>
    public const string DefaultLcdColor = "#FF3B2F";

    /// <summary>Default accent color (red).</summary>
    public const string DefaultAccentColor = "#D4281C";

    /// <summary>Default write speed in ×.</summary>
    public const int DefaultSpeedX = 16;

    /// <summary>Default seconds of each track in Intro scan.</summary>
    public const int DefaultIntroScanSeconds = 10;

    /// <summary>Allowed Intro scan seconds.</summary>
    public const int MinIntroScanSeconds = 3, MaxIntroScanSeconds = 30;

    /// <summary>Default seconds on each side of a track change in Across changes.</summary>
    public const int DefaultAcrossChangeSeconds = 5;

    /// <summary>Allowed Across changes seconds (per side).</summary>
    public const int MinAcrossChangeSeconds = 2, MaxAcrossChangeSeconds = 15;

    /// <summary>CD-Text language code for Spanish (EBU Tech 3264).</summary>
    public const byte CdTextLanguageSpanish = 0x0A;

    /// <summary>Creates settings with defaults; the UI language follows <see cref="CultureInfo.CurrentUICulture"/>.</summary>
    public AppSettings() : this(CultureInfo.CurrentUICulture) { }

    /// <summary>Creates settings with defaults; the UI language follows <paramref name="uiCulture"/>.</summary>
    public AppSettings(CultureInfo uiCulture) => UiLanguage = Localizer.Normalize(uiCulture.Name);

    // --- Appearance ---

    /// <summary>Theme; dark by default.</summary>
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>LCD color as <c>#RRGGBB</c>.</summary>
    public string LcdColor { get; set; } = DefaultLcdColor;

    /// <summary>Accent color as <c>#RRGGBB</c>.</summary>
    public string AccentColor { get; set; } = DefaultAccentColor;

    /// <summary>UI language, <c>es</c> or <c>en</c>.</summary>
    public string UiLanguage { get; set; }

    // --- Burn defaults ---

    /// <summary>Preferred write speed in ×; the drive's nearest lower speed is used if absent.</summary>
    public int SpeedX { get; set; } = DefaultSpeedX;

    /// <summary>Pause between tracks, in sectors (75 per second). 0 by default (spec §9.2).</summary>
    public int PauseSectors { get; set; }

    /// <summary>Initial digital silence inside track 1 index 1, in sectors. 3 s by default.</summary>
    public int InitialSilenceSectors { get; set; } = 225;

    /// <summary>ReplayGain mode.</summary>
    public ReplayGainMode ReplayGain { get; set; } = ReplayGainMode.Off;

    /// <summary>Simulation (Test Write).</summary>
    public bool TestWrite { get; set; }

    /// <summary>Number of copies.</summary>
    public int Copies { get; set; } = 1;

    /// <summary>Verify after burning.</summary>
    public bool Verify { get; set; } = true;

    /// <summary>Verification mode: every sector (default) or a quick sampling of each track.</summary>
    public VerifyMode VerifyMode { get; set; } = VerifyMode.Full;

    /// <summary>
    /// Eject the disc when a run ends successfully (after the verification and the last copy). On by default; a
    /// simulation keeps its own reload flow.
    /// </summary>
    public bool EjectWhenDone { get; set; } = true;

    // --- CD-Text ---

    /// <summary>CD-Text block language code (EBU Tech 3264); Spanish by default.</summary>
    public byte CdTextLanguage { get; set; } = CdTextLanguageSpanish;

    /// <summary>Restrict CD-Text to ASCII instead of ISO-8859-1.</summary>
    public bool AsciiOnly { get; set; }

    // --- Metadata ---

    /// <summary>Initial state of the "Extra" columns toggle.</summary>
    public bool ExtraDefault { get; set; }

    // --- Player ---

    /// <summary>Seconds of each track in Intro scan (3–30, 10 by default).</summary>
    public int IntroScanSeconds { get; set; } = DefaultIntroScanSeconds;

    /// <summary>Seconds on each side of a track change in Across changes (2–15, 5 by default).</summary>
    public int AcrossChangeSeconds { get; set; } = DefaultAcrossChangeSeconds;

    // --- Drive ---

    /// <summary>Selected recorder's <c>DriveId.Id</c> when several are present; null = first.</summary>
    public string? DriveId { get; set; }

    /// <summary>Drive identities (vendor|product|firmware) that ignored Test Write and burned for real: no simulation for them.</summary>
    public List<string> TestWriteNotHonoredDrives { get; set; } = [];

    /// <summary>Drive identities whose simulation left the disc blank: no warning before simulating on them.</summary>
    public List<string> TestWriteConfirmedDrives { get; set; } = [];
}
