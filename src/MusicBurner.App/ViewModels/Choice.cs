using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// A selectable value with a display label built by <paramref name="label"/>; the label is re-read when the
/// UI language changes. Call <see cref="Dispose"/> when the owning view model goes away.
/// </summary>
public sealed class Choice<T>(T value, Func<Localizer, string> label) : ObservableObject, IDisposable
{
    private bool _subscribed;

    /// <summary>The value.</summary>
    public T Value { get; } = value;

    /// <summary>Localized label.</summary>
    public string Label
    {
        get
        {
            if (!_subscribed)
            {
                Localizer.Instance.LanguageChanged += OnLanguageChanged;
                _subscribed = true;
            }

            return label(Localizer.Instance);
        }
    }

    /// <summary>Creates a choice whose label is the resource <paramref name="key"/>.</summary>
    public static Choice<T> Keyed(T value, string key) => new(value, l => l[key]);

    /// <summary>Creates a choice with a fixed, non-translatable label (numbers, units).</summary>
    public static Choice<T> Fixed(T value, string text) => new(value, _ => text);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_subscribed) Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        _subscribed = false;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(Label));
}
