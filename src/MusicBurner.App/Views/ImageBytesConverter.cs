using System.Diagnostics;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace MusicBurner.App.Views;

/// <summary>
/// Decodes image bytes (cover thumbnail) to a small bitmap; null when there are none, they are not a JPEG/PNG of sane
/// dimensions (<see cref="Services.CoverImage.IsSafeToDecode"/>), or they cannot be decoded.
/// </summary>
public sealed class ImageBytesConverter : IValueConverter
{
    /// <summary>Width the image is decoded to (the thumbnail is 56 px; twice that for high-DPI screens).</summary>
    private const int DecodeWidth = 128;

    /// <summary>Shared instance.</summary>
    public static ImageBytesConverter Instance { get; } = new();

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes) return null;
        // The bytes may come from an audio file's tags: only JPEG/PNG of sane declared dimensions reach the decoder.
        if (!Services.CoverImage.IsSafeToDecode(bytes))
        {
            Trace.TraceWarning($"Cover thumbnail skipped: not a JPEG/PNG of at most {Services.CoverImage.MaxThumbnailPixels} pixels.");
            return null;
        }

        try
        {
            using var s = new MemoryStream(bytes, writable: false);
            return Bitmap.DecodeToWidth(s, DecodeWidth);
        }
        catch (Exception ex)
        {
            // Out of memory included: a thumbnail that cannot be decoded must never take the app down.
            Trace.TraceWarning($"Cover thumbnail could not be decoded: {ex.Message}");
            return null;
        }
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
