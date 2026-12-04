using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;

namespace MusicBurner.App.ViewModels;

/// <summary>Non-generic view of a <see cref="Choice{T}"/>, used as <c>x:DataType</c> in item templates.</summary>
public interface ILabeled
{
    /// <summary>Localized label.</summary>
    string Label { get; }
}

/// <summary>
/// A selectable value with a display label built by <paramref name="label"/>; the label is re-read when the
/// UI language changes. Call <see cref="Dispose"/> when the owning view model goes away.
/// </summary>
public class Choice<T>(T value, Func<Localizer, string> label) : ObservableObject, ILabeled, IDisposable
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

    /// <inheritdoc />
    public void Dispose()
    {
        if (_subscribed) Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        _subscribed = false;
        GC.SuppressFinalize(this);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(Label));
}

/// <summary>Speed dropdown entry: <c>16x</c> on the closed box, <c>16x · recommended</c> in the list.</summary>
public sealed class SpeedChoice(SpeedOption option)
    : Choice<SpeedOption>(option, l => option.LabelKey.Length == 0 ? option.Short : $"{option.Short} · {l[option.LabelKey]}")
{
    /// <summary>Compact text, e.g. <c>16x</c>.</summary>
    public string Short => Value.Short;
}
