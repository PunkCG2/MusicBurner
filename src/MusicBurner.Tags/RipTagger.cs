using System.Globalization;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;

namespace MusicBurner.Tags;

/// <summary>
/// Translates <see cref="RipTags"/> into a <see cref="TagWriter.Write"/> call (CD rip spec §6.3).
/// Null, empty or blank values (and numbers below 1) are left out, so they are not written.
/// </summary>
public sealed class RipTagger : IRipTagger
{
    /// <inheritdoc />
    public void Write(string path, RipTags tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        var cdText = new Dictionary<CdTextField, string?>();
        AddText(cdText, CdTextField.Title, tags.Title);
        AddText(cdText, CdTextField.Performer, tags.Artist);

        var disc = new Dictionary<DiscTagField, string?>();
        AddText(disc, DiscTagField.AlbumTitle, tags.Album);
        AddText(disc, DiscTagField.AlbumArtist, tags.AlbumArtist);
        AddText(disc, DiscTagField.Genre, tags.Genre);

        var extra = new Dictionary<string, string?>(StringComparer.Ordinal);
        AddText(extra, ExtraKeys.Year, tags.Year);
        AddNumber(extra, ExtraKeys.TrackNumber, tags.TrackNumber);
        AddNumber(extra, ExtraKeys.TrackCount, tags.TrackCount);
        AddNumber(extra, ExtraKeys.DiscNumber, tags.DiscNumber);
        AddNumber(extra, ExtraKeys.DiscCount, tags.DiscCount);
        AddText(extra, ExtraKeys.Cover, tags.CoverPath);
        AddText(extra, ExtraKeys.MusicBrainzReleaseId, tags.MusicBrainzReleaseId);
        AddText(extra, ExtraKeys.MusicBrainzTrackId, tags.MusicBrainzRecordingId);

        TagWriter.Write(path, cdText, extra, disc);
    }

    private static void AddText<TKey>(Dictionary<TKey, string?> map, TKey key, string? value)
        where TKey : notnull
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            map[key] = value;
        }
    }

    private static void AddNumber(Dictionary<string, string?> map, string key, int? value)
    {
        if (value is > 0)
        {
            map[key] = value.Value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
