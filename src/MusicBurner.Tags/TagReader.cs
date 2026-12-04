using System.Globalization;
using MusicBurner.Core.Model;

namespace MusicBurner.Tags;

/// <summary>Reads an audio file's tags and maps them to CD-Text fields (spec §7.1).</summary>
public static class TagReader
{
    /// <summary>Reads <paramref name="path"/>. Missing tags yield empty dictionaries and null values.</summary>
    /// <exception cref="TagLib.UnsupportedFormatException">The format is not supported by TagLib#.</exception>
    /// <exception cref="TagLib.CorruptFileException">The file is corrupt.</exception>
    public static TrackTags Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        using var file = TagLib.File.Create(path);
        // No native tag (e.g. ID3v1-only MP3, APE, RIFF INFO): fall back to TagLib#'s combined tag.
        var access = TagMapping.Open(file, create: false) ?? new GenericAccess(file.Tag);

        var cdText = new Dictionary<CdTextField, string>();
        foreach (var (field, key) in access.Map.Track)
        {
            if (access.Get(key) is { } v)
            {
                cdText[field] = v;
            }
        }

        var album = access.Get(access.Map.AlbumTitle);
        var albumArtist = access.Get(access.Map.AlbumArtist);
        var upc = access.Map.Upc.Select(access.Get).FirstOrDefault(v => v is not null);

        var tag = access.Tag;
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        AddIfPresent(extra, ExtraKeys.Year, tag.Year);
        AddIfPresent(extra, ExtraKeys.Comment, TagMapping.NullIfEmpty(tag.Comment));
        AddIfPresent(extra, ExtraKeys.Label, access.Map.Label.Select(access.Get).FirstOrDefault(v => v is not null));
        AddIfPresent(extra, ExtraKeys.TrackNumber, tag.Track);
        AddIfPresent(extra, ExtraKeys.DiscNumber, tag.Disc);

        // ReplayGain through the combined tag: TagLib# knows the native key per format
        // (TXXX:REPLAYGAIN_*, REPLAYGAIN_* Vorbis fields, ASF attributes).
        var combined = file.Tag;
        return new TrackTags(
            cdText,
            extra,
            album,
            albumArtist,
            upc,
            NullIfNaN(combined.ReplayGainTrackGain),
            NullIfNaN(combined.ReplayGainAlbumGain),
            NullIfNaN(combined.ReplayGainTrackPeak),
            TagMapping.ReadCover(combined.Pictures));
    }

    private static void AddIfPresent(Dictionary<string, string> extra, string key, string? value)
    {
        if (value is not null)
        {
            extra[key] = value;
        }
    }

    private static void AddIfPresent(Dictionary<string, string> extra, string key, uint value)
    {
        if (value != 0)
        {
            extra[key] = value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static double? NullIfNaN(double v) => double.IsNaN(v) ? null : v;
}
