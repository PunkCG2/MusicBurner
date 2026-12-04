using MusicBurner.Core.Model;

namespace MusicBurner.Tags;

/// <summary>Suggested disc-level values derived from the tracks' tags (spec §7.1).</summary>
public static class DiscDefaults
{
    /// <summary>
    /// Disc values for Title (album), Performer (album artist), Genre and UpcEan: the most common non-empty
    /// value among the tracks (ties go to the first one seen). If no track has an album artist,
    /// Performer is the artist shared by every track, or null if they differ.
    /// Every returned key is present; null means "no suggestion".
    /// </summary>
    public static IDictionary<CdTextField, string?> FromTracks(IEnumerable<TrackTags> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var list = tracks.ToList();

        var performer = MostCommon(list.Select(t => t.AlbumArtist)) ?? CommonToAll(list.Select(t => Get(t, CdTextField.Performer)));

        return new Dictionary<CdTextField, string?>
        {
            [CdTextField.Title] = MostCommon(list.Select(t => t.AlbumTitle)),
            [CdTextField.Performer] = performer,
            [CdTextField.Genre] = MostCommon(list.Select(t => Get(t, CdTextField.Genre))),
            [CdTextField.UpcEan] = MostCommon(list.Select(t => t.Upc)),
        };
    }

    private static string? Get(TrackTags t, CdTextField f) => t.CdText.TryGetValue(f, out var v) ? v : null;

    private static string? MostCommon(IEnumerable<string?> values)
    {
        // Insertion-ordered so that the first value seen wins ties.
        var counts = new OrderedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                counts[v] = counts.GetValueOrDefault(v) + 1;
            }
        }

        string? best = null;
        var bestCount = 0;
        foreach (var (v, c) in counts)
        {
            if (c > bestCount)
            {
                best = v;
                bestCount = c;
            }
        }

        return best;
    }

    private static string? CommonToAll(IEnumerable<string?> values)
    {
        string? common = null;
        foreach (var v in values)
        {
            if (string.IsNullOrWhiteSpace(v))
            {
                return null;
            }

            if (common is null)
            {
                common = v;
            }
            else if (!string.Equals(common, v, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return common;
    }
}
