using System.Globalization;
using MusicBurner.Core.Model;

namespace MusicBurner.Tags;

/// <summary>Writes CD-Text and Extra values back to an audio file in its native tag format (spec §11.2).</summary>
public static class TagWriter
{
    /// <summary>
    /// Writes <paramref name="cdText"/> and <paramref name="extra"/> to <paramref name="path"/>.
    /// <list type="bullet">
    /// <item>A key absent from a dictionary leaves that tag untouched.</item>
    /// <item>A null or empty value removes the tag.</item>
    /// <item>Disc-only fields (Message, UpcEan) and fields without a native mapping (e.g. ASF arranger) are ignored.</item>
    /// <item>An existing ID3v2 tag keeps its version (v2.3 stays v2.3); a new ID3v2 tag uses TagLib#'s <c>Id3v2.Tag.DefaultVersion</c>.</item>
    /// <item>Unknown Extra keys are ignored; numeric keys (<see cref="ExtraKeys.Year"/>, track and disc numbers) must parse as unsigned integers.</item>
    /// </list>
    /// </summary>
    /// <exception cref="ArgumentException">A numeric Extra value is not an unsigned integer.</exception>
    public static void Write(
        string path,
        IReadOnlyDictionary<CdTextField, string?> cdText,
        IReadOnlyDictionary<string, string?> extra)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(cdText);
        ArgumentNullException.ThrowIfNull(extra);

        // Validate before touching the file.
        var year = ParseNumber(extra, ExtraKeys.Year);
        var track = ParseNumber(extra, ExtraKeys.TrackNumber);
        var disc = ParseNumber(extra, ExtraKeys.DiscNumber);

        using var file = TagLib.File.Create(path);
        var access = TagMapping.Open(file, create: true)
            ?? throw new NotSupportedException($"Cannot create a tag in '{path}'.");

        foreach (var (field, value) in cdText)
        {
            if (access.Map.Track.TryGetValue(field, out var key))
            {
                access.Set(key, value);
            }
        }

        var tag = access.Tag;
        if (year is { } y)
        {
            tag.Year = y;
        }

        if (track is { } t)
        {
            tag.Track = t;
        }

        if (disc is { } d)
        {
            tag.Disc = d;
        }

        if (extra.TryGetValue(ExtraKeys.Comment, out var comment))
        {
            tag.Comment = TagMapping.NullIfEmpty(comment);
        }

        if (extra.TryGetValue(ExtraKeys.Label, out var label) && access.Map.Label.Count > 0)
        {
            access.Set(access.Map.Label[0], label);
        }

        file.Save();
    }

    /// <summary>Null if the key is absent; 0 (clears the tag) for null/empty; the parsed value otherwise.</summary>
    private static uint? ParseNumber(IReadOnlyDictionary<string, string?> extra, string key)
    {
        if (!extra.TryGetValue(key, out var raw))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        return uint.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"Extra '{key}' must be an unsigned integer, got '{raw}'.", nameof(extra));
    }
}
