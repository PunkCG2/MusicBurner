using System.Globalization;
using MusicBurner.Core.Model;

namespace MusicBurner.Tags;

/// <summary>Writes CD-Text and Extra values back to an audio file in its native tag format (spec §11.2).</summary>
public static class TagWriter
{
    /// <summary>
    /// Writes <paramref name="cdText"/>, <paramref name="extra"/> and <paramref name="disc"/> to <paramref name="path"/>.
    /// <list type="bullet">
    /// <item>A key absent from a dictionary leaves that tag untouched.</item>
    /// <item>A null or empty value removes the tag.</item>
    /// <item>Disc-only CD-Text fields in <paramref name="cdText"/> (Message, UpcEan, Genre) and fields without a native
    /// mapping (e.g. ASF arranger) are ignored; genre, album, album artist and UPC go in <paramref name="disc"/>.</item>
    /// <item><see cref="ExtraKeys.Cover"/> is an image path: it replaces the front cover ("" or null removes it); other pictures are kept.</item>
    /// <item>Year is not rewritten when it equals the stored year, so a full date (e.g. 1997-05-12) is not truncated.</item>
    /// <item>An existing ID3v2 tag keeps its version (v2.3 stays v2.3); a new ID3v2 tag uses TagLib#'s <c>Id3v2.Tag.DefaultVersion</c>.</item>
    /// <item>Unknown Extra keys are ignored; numeric keys (<see cref="ExtraKeys.Year"/>, track and disc numbers and totals) must parse as unsigned integers.</item>
    /// <item><see cref="ExtraKeys.MusicBrainzReleaseId"/> and <see cref="ExtraKeys.MusicBrainzTrackId"/> go to TagLib#'s MusicBrainz properties.</item>
    /// </list>
    /// </summary>
    /// <exception cref="ArgumentException">A numeric Extra value is not an unsigned integer.</exception>
    /// <exception cref="FileNotFoundException">The <see cref="ExtraKeys.Cover"/> image does not exist.</exception>
    public static void Write(
        string path,
        IReadOnlyDictionary<CdTextField, string?> cdText,
        IReadOnlyDictionary<string, string?> extra,
        IReadOnlyDictionary<DiscTagField, string?>? disc = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(cdText);
        ArgumentNullException.ThrowIfNull(extra);

        // Validate before touching the file.
        var year = ParseNumber(extra, ExtraKeys.Year);
        var track = ParseNumber(extra, ExtraKeys.TrackNumber);
        var discNumber = ParseNumber(extra, ExtraKeys.DiscNumber);
        var trackCount = ParseNumber(extra, ExtraKeys.TrackCount);
        var discCount = ParseNumber(extra, ExtraKeys.DiscCount);
        var hasCover = extra.TryGetValue(ExtraKeys.Cover, out var cover);
        if (!string.IsNullOrEmpty(cover) && !File.Exists(cover))
        {
            throw new FileNotFoundException($"Cover image '{cover}' not found.", cover);
        }

        using var file = TagLib.File.Create(path);
        var access = TagMapping.Open(file, create: true)
            ?? throw new NotSupportedException($"Cannot create a tag in '{path}'.");

        foreach (var (field, value) in cdText)
        {
            if (!InheritableValue.IsDiscOnly(field) && access.Map.Track.TryGetValue(field, out var key))
            {
                access.Set(key, value);
            }
        }

        foreach (var (field, value) in disc ?? new Dictionary<DiscTagField, string?>())
        {
            switch (field)
            {
                case DiscTagField.AlbumTitle:
                    access.Set(access.Map.AlbumTitle, value);
                    break;
                case DiscTagField.AlbumArtist:
                    access.Set(access.Map.AlbumArtist, value);
                    break;
                case DiscTagField.Upc:
                    SetFirstClearOthers(access, access.Map.Upc, value);
                    break;
                case DiscTagField.Genre when access.Map.Track.TryGetValue(CdTextField.Genre, out var genreKey):
                    access.Set(genreKey, value);
                    break;
            }
        }

        var tag = access.Tag;
        if (year is { } y && y != tag.Year)
        {
            tag.Year = y;
        }

        if (track is { } t)
        {
            tag.Track = t;
        }

        if (trackCount is { } tc)
        {
            tag.TrackCount = tc;
        }

        if (discNumber is { } d)
        {
            tag.Disc = d;
        }

        if (discCount is { } dc)
        {
            tag.DiscCount = dc;
        }

        if (extra.TryGetValue(ExtraKeys.MusicBrainzReleaseId, out var releaseId))
        {
            tag.MusicBrainzReleaseId = TagMapping.NullIfEmpty(releaseId);
        }

        if (extra.TryGetValue(ExtraKeys.MusicBrainzTrackId, out var trackId))
        {
            tag.MusicBrainzTrackId = TagMapping.NullIfEmpty(trackId);
        }

        if (hasCover)
        {
            TagMapping.WriteCover(TagMapping.PictureTag(file, access), cover);
        }

        if (extra.TryGetValue(ExtraKeys.Comment, out var comment))
        {
            tag.Comment = TagMapping.NullIfEmpty(comment);
        }

        if (extra.TryGetValue(ExtraKeys.Label, out var label))
        {
            SetFirstClearOthers(access, access.Map.Label, label);
        }

        file.Save();
    }

    /// <summary>
    /// Writes the primary key (first in <paramref name="keys"/>) and removes the alternatives, so the
    /// reader (which takes the first present key) sees exactly the value written.
    /// </summary>
    private static void SetFirstClearOthers(NativeTagAccess access, IReadOnlyList<string> keys, string? value)
    {
        for (var i = 0; i < keys.Count; i++)
        {
            access.Set(keys[i], i == 0 ? value : null);
        }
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
