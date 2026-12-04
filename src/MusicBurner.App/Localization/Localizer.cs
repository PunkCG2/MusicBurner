using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace MusicBurner.App.Localization;

/// <summary>
/// UI string lookup backed by <c>Resources/Strings*.resx</c>. Views bind through the indexer
/// (see <see cref="LocExtension"/>), so changing <see cref="Language"/> refreshes every bound text.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    /// <summary>Languages the UI ships with (spec §11.5).</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = ["es", "en"];

    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    /// <summary>Process-wide instance used by views and view models.</summary>
    public static Localizer Instance { get; } = new();

    /// <summary>The resource manager for <c>Strings.resx</c>.</summary>
    public static ResourceManager ResourceManager { get; } =
        new("MusicBurner.App.Resources.Strings", typeof(Localizer).Assembly);

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after <see cref="Language"/> changes.</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>Current UI language: <c>es</c> or <c>en</c>.</summary>
    public string Language
    {
        get => _culture.TwoLetterISOLanguageName;
        set
        {
            var lang = Normalize(value);
            if (lang == Language) return;
            _culture = CultureInfo.GetCultureInfo(lang);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Culture used for UI strings.</summary>
    public CultureInfo Culture => _culture;

    /// <summary>Localized string for <paramref name="key"/>; the key itself if missing.</summary>
    public string this[string key] => ResourceManager.GetString(key, _culture) ?? key;

    /// <summary>Localized composite format applied to <paramref name="args"/>.</summary>
    public string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, this[key], args);

    /// <summary>Maps a culture name to a supported UI language: <c>es</c> for <c>es</c>/<c>es-*</c>, otherwise <c>en</c>.</summary>
    public static string Normalize(string? cultureName) =>
        cultureName is not null && (cultureName.Equals("es", StringComparison.OrdinalIgnoreCase)
                                    || cultureName.StartsWith("es-", StringComparison.OrdinalIgnoreCase))
            ? "es"
            : "en";
}
