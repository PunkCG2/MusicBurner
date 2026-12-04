using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MusicBurner.App.Views;

/// <summary>Converts a <c>#RRGGBB</c> string to a solid brush (Options swatches).</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    /// <summary>Shared instance.</summary>
    public static HexToBrushConverter Instance { get; } = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && Color.TryParse(s, out var c) ? new SolidColorBrush(c) : null;

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
