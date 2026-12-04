using Avalonia.Data;

namespace MusicBurner.App.Localization;

/// <summary>
/// XAML markup extension <c>{loc:Loc Key}</c>: a one-way binding to <see cref="Localizer"/>'s indexer,
/// so texts follow live language changes. Views never contain literal UI strings.
/// </summary>
public sealed class LocExtension(string key)
{
    /// <summary>Resource key in <c>Strings.resx</c>.</summary>
    public string Key { get; } = key;

    /// <summary>Builds the binding.</summary>
    public object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding($"[{Key}]") { Source = Localizer.Instance, Mode = BindingMode.OneWay };
}
