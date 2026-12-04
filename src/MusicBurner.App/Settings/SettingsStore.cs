using System.Text.Json;
using System.Text.Json.Serialization;
using MusicBurner.App.Localization;

namespace MusicBurner.App.Settings;

/// <summary>
/// Portable settings (spec §3): <c>MusicBurner.settings.json</c> next to the executable; if that folder
/// cannot be written, the same file under <see cref="Environment.SpecialFolder.ApplicationData"/>/MusicBurner.
/// </summary>
public sealed class SettingsStore
{
    /// <summary>Settings file name.</summary>
    public const string FileName = "MusicBurner.settings.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _exeDir;
    private readonly string _fallbackDir;

    /// <summary>Uses the executable folder and <c>%APPDATA%/MusicBurner</c> (or <c>~/.config/MusicBurner</c>).</summary>
    public SettingsStore()
        : this(AppContext.BaseDirectory,
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicBurner"))
    {
    }

    /// <summary>Uses explicit folders (tests).</summary>
    public SettingsStore(string exeDir, string fallbackDir)
    {
        _exeDir = exeDir;
        _fallbackDir = fallbackDir;
    }

    /// <summary>True when settings live in the ApplicationData fallback (shown as a notice in Options).</summary>
    public bool UsingFallback { get; private set; }

    /// <summary>Path of the portable settings file.</summary>
    public string PortablePath => Path.Combine(_exeDir, FileName);

    /// <summary>Path of the fallback settings file.</summary>
    public string FallbackPath => Path.Combine(_fallbackDir, FileName);

    /// <summary>Full path of the file currently in use.</summary>
    public string CurrentPath => UsingFallback ? FallbackPath : PortablePath;

    /// <summary>
    /// Loads settings: the portable file if its folder is writable, otherwise the fallback.
    /// Missing or unreadable files yield defaults.
    /// </summary>
    public AppSettings Load()
    {
        UsingFallback = !CanWrite(_exeDir, PortablePath);
        var settings = TryRead(CurrentPath)
                       ?? (UsingFallback ? TryRead(PortablePath) : null) // read-only portable copy still applies
                       ?? new AppSettings();
        Sanitize(settings);
        return settings;
    }

    /// <summary>Saves next to the executable; falls back to ApplicationData if that fails.</summary>
    public void Save(AppSettings settings)
    {
        var text = JsonSerializer.Serialize(settings, Json);
        if (!UsingFallback)
        {
            try
            {
                File.WriteAllText(PortablePath, text);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                UsingFallback = true;
            }
        }

        Directory.CreateDirectory(_fallbackDir);
        File.WriteAllText(FallbackPath, text);
    }

    private static AppSettings? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>True if <paramref name="file"/> can be created or overwritten in <paramref name="dir"/>.</summary>
    private static bool CanWrite(string dir, string file)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            if (File.Exists(file))
            {
                using (File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { }
                return true;
            }

            var probe = Path.Combine(dir, $".{FileName}.{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Sanitize(AppSettings s)
    {
        s.UiLanguage = Localizer.Normalize(s.UiLanguage);
        if (!ColorHex.TryParse(s.LcdColor, out _)) s.LcdColor = AppSettings.DefaultLcdColor;
        if (!ColorHex.TryParse(s.AccentColor, out _)) s.AccentColor = AppSettings.DefaultAccentColor;
        if (s.SpeedX <= 0) s.SpeedX = AppSettings.DefaultSpeedX;
        s.PauseSectors = Math.Clamp(s.PauseSectors, 0, 10 * 75);
        s.InitialSilenceSectors = Math.Clamp(s.InitialSilenceSectors, 0, 10 * 75);
        s.Copies = Math.Clamp(s.Copies, 1, 99);
    }
}
