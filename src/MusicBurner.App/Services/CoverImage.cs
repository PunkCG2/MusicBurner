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
/// <param name="Error">Why it was not set (unreadable file), or null.</param>
/// <param name="Warning">Set, but worth telling the user (large file, not JPEG/PNG), or null.</param>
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
    /// Checks <paramref name="path"/>: (error, null) when it does not exist or cannot be read; (null, warning) when it
    /// is larger than <see cref="LargeBytes"/> or not a JPEG/PNG image; (null, null) when fine.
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
        var warnings = new List<string>();
        if (!IsJpegOrPng(header.AsSpan(0, read))) warnings.Add(loc["CoverNotJpegPng"]);
        if (length > LargeBytes) warnings.Add(loc.Format("CoverLarge", length / (1024.0 * 1024.0)));
        return (null, warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings));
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
