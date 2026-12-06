using MusicBurner.App.Localization;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Services;

/// <summary>Asks the user for an image file (the view implements it with the platform file picker).</summary>
public interface IImagePicker
{
    /// <summary>Picks one image (JPEG or PNG); null when cancelled.</summary>
    Task<string?> PickImageAsync(string title);
}

/// <summary>Outcome of choosing a cover image.</summary>
/// <param name="Applied">The image was set.</param>
/// <param name="Path">The chosen file (null when cancelled).</param>
/// <param name="Error">Why it was not set (unreadable file, not a JPEG/PNG image), or null.</param>
/// <param name="Warning">Set, but worth telling the user (large file), or null.</param>
public sealed record CoverPickResult(bool Applied, string? Path, string? Error, string? Warning)
{
    /// <summary>Nothing chosen.</summary>
    public static CoverPickResult Cancelled { get; } = new(false, null, null, null);
}

/// <summary>
/// Cover images (spec §11.2): validation of a chosen file and the cover a track gets written. The cover is a tag only:
/// it is never part of CD-Text or of the burned disc.
/// </summary>
public static class CoverImage
{
    /// <summary>Above this size the user is warned (the image is embedded in every audio file).</summary>
    public const long LargeBytes = 5L * 1024 * 1024;

    /// <summary>Extensions offered by the picker.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".jpg", ".jpeg", ".png"];

    /// <summary>
    /// Checks <paramref name="path"/>: (error, null) when it does not exist, cannot be read or is not a JPEG/PNG image
    /// (any other file would be embedded as is, whatever it holds); (null, warning) when it is larger than
    /// <see cref="LargeBytes"/>; (null, null) when fine.
    /// </summary>
    public static (string? Error, string? Warning) Check(string path, Localizer? loc = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        loc ??= Localizer.Instance;
        long length;
        var header = new byte[8];
        var read = 0;
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = s.Length;
            while (read < header.Length)
            {
                var n = s.Read(header, read, header.Length - read);
                if (n == 0) break;
                read += n;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (loc.Format("CoverUnreadable", Path.GetFileName(path), ex.Message), null);
        }

        if (length == 0) return (loc.Format("CoverUnreadable", Path.GetFileName(path), loc["CoverEmptyFile"]), null);
        if (!IsJpegOrPng(header.AsSpan(0, read))) return (loc.Format("CoverUnreadable", Path.GetFileName(path), loc["CoverNotJpegPng"]), null);
        return (null, length > LargeBytes ? loc.Format("CoverLarge", length / (1024.0 * 1024.0)) : null);
    }

    /// <summary>
    /// Largest image decoded for the thumbnail, in pixels (40 MP, far above any real cover). Covers come from the audio
    /// files themselves, so a crafted one could declare huge dimensions and make the decoder allocate gigabytes.
    /// </summary>
    public const long MaxThumbnailPixels = 40_000_000;

    /// <summary>Largest image file decoded for the thumbnail, in bytes.</summary>
    public const int MaxThumbnailBytes = 32 * 1024 * 1024;

    /// <summary>
    /// True when <paramref name="data"/> is a JPEG or PNG whose declared dimensions are known and within
    /// <see cref="MaxThumbnailPixels"/>, and whose size is within <see cref="MaxThumbnailBytes"/>: only such images are
    /// decoded for the thumbnail.
    /// </summary>
    public static bool IsSafeToDecode(ReadOnlySpan<byte> data) =>
        data.Length <= MaxThumbnailBytes
        && TryReadDimensions(data, out var width, out var height)
        && width > 0 && height > 0 && (long)width * height <= MaxThumbnailPixels;

    /// <summary>Declared width and height of a PNG (IHDR) or JPEG (first SOF segment); false for anything else.</summary>
    public static bool TryReadDimensions(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] && data.Length >= 24
            && data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            width = (int)Math.Min(int.MaxValue, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[16..]));
            height = (int)Math.Min(int.MaxValue, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
            return true;
        }

        if (data is not [0xFF, 0xD8, ..]) return false;
        var i = 2;
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF) return false;
            var marker = data[i + 1];
            if (marker == 0xFF)
            {
                i++; // Fill byte.
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2; // Standalone marker, no length.
                continue;
            }

            if (marker is 0xD9 or 0xDA) return false; // End of image or start of scan before any frame header.
            var length = (data[i + 2] << 8) | data[i + 3];
            if (length < 2) return false;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (i + 9 > data.Length) return false;
                height = (data[i + 5] << 8) | data[i + 6];
                width = (data[i + 7] << 8) | data[i + 8];
                return true;
            }

            i += 2 + length;
        }

        return false;
    }

    /// <summary>JPEG (FF D8 FF) or PNG (89 'PNG') signature.</summary>
    public static bool IsJpegOrPng(ReadOnlySpan<byte> header) =>
        header is [0xFF, 0xD8, 0xFF, ..] || header is [0x89, 0x50, 0x4E, 0x47, ..];

    /// <summary>The track's own cover path (<see cref="ExtraKeys.Cover"/>), or null.</summary>
    public static string? Own(TrackItem t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return t.Extra.TryGetValue(ExtraKeys.Cover, out var v) && !string.IsNullOrEmpty(v) ? v : null;
    }

    /// <summary>
    /// The cover written to <paramref name="t"/>: its own image, else the album cover (<see cref="DiscMetadata.Cover"/>:
    /// a path, "" = remove, null = leave the file's pictures alone).
    /// </summary>
    public static string? Effective(DiscMetadata disc, TrackItem t)
    {
        ArgumentNullException.ThrowIfNull(disc);
        return Own(t) ?? disc.Cover;
    }

    /// <summary>The embedded front cover of <paramref name="path"/>, or null (no picture, unreadable file).</summary>
    public static byte[]? ReadEmbedded(string path)
    {
        try
        {
            return File.Exists(path) ? TagReader.Read(path).Cover?.Data : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The bytes of the image file <paramref name="path"/>, or null when it cannot be read.</summary>
    public static byte[]? ReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
