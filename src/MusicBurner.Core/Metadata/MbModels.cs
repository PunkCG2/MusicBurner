namespace MusicBurner.Core.Metadata;

/// <summary>A track of the chosen medium of a MusicBrainz release.</summary>
/// <param name="Number">Position of the track on the medium (1-based).</param>
/// <param name="Title">Track title.</param>
/// <param name="Artist">Credited names joined with their join phrases (the release credit when the track has none).</param>
/// <param name="RecordingId">MBID of the recording, when MusicBrainz gives one.</param>
public sealed record MbTrack(int Number, string Title, string Artist, string? RecordingId);

/// <summary>A MusicBrainz release, reduced to what a rip needs. Every string is cleaned (see design §6.4).</summary>
/// <param name="Id">Release MBID.</param>
/// <param name="Title">Release title.</param>
/// <param name="Artist">Credited names joined with their join phrases.</param>
/// <param name="IsVariousArtists">Whether the release credit includes the "Various Artists" artist.</param>
/// <param name="Country">Release country code, if known.</param>
/// <param name="Date">Release date as MusicBrainz gives it (YYYY, YYYY-MM or YYYY-MM-DD), if known.</param>
/// <param name="Format">Format of the chosen medium ("CD", "Enhanced CD"...), if known.</param>
/// <param name="Label">Name of the first label, if any.</param>
/// <param name="DiscNumber">Position of the medium that matches the disc in the drive.</param>
/// <param name="DiscCount">Number of media of the release.</param>
/// <param name="HasFrontCover">Whether the Cover Art Archive has a front image for the release.</param>
/// <param name="Tracks">Tracks of the chosen medium.</param>
public sealed record MbRelease(
    string Id,
    string Title,
    string Artist,
    bool IsVariousArtists,
    string? Country,
    string? Date,
    string? Format,
    string? Label,
    int DiscNumber,
    int DiscCount,
    bool HasFrontCover,
    IReadOnlyList<MbTrack> Tracks);

/// <summary>Outcome of a release lookup.</summary>
public enum LookupStatus
{
    /// <summary>The Disc ID matched: the releases describe this disc.</summary>
    Found,

    /// <summary>The Disc ID did not match but the TOC search found candidates. Never accepted without the user.</summary>
    Suggestions,

    /// <summary>Neither the Disc ID nor the TOC matched anything.</summary>
    NoMatch,

    /// <summary>Network error, timeout or unreadable answer: the service could not be asked.</summary>
    Offline,

    /// <summary>MusicBrainz answered but is busy (429, 503 rate limit or another 5xx), also on the one retry.</summary>
    Busy,
}

/// <summary>Result of <see cref="IReleaseLookup.LookupAsync"/>. <see cref="Releases"/> is empty unless the status is
/// <see cref="LookupStatus.Found"/> or <see cref="LookupStatus.Suggestions"/>.</summary>
public sealed record LookupResult(LookupStatus Status, IReadOnlyList<MbRelease> Releases);

/// <summary>Cleans strings that come from the network (design §6.4: untrusted data).</summary>
internal static class MbText
{
    /// <summary>Maximum length of any string taken from a response.</summary>
    public const int MaxLength = 200;

    /// <summary>Removes control characters and truncates to <see cref="MaxLength"/> characters without splitting a
    /// surrogate pair. Returns null for null.</summary>
    public static string? Clean(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var sb = new System.Text.StringBuilder(Math.Min(value.Length, MaxLength));
        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                continue;
            }
            if (sb.Length == MaxLength)
            {
                break;
            }
            sb.Append(c);
        }

        // Do not leave half of a surrogate pair at the end.
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1]))
        {
            sb.Length--;
        }
        return sb.ToString();
    }

    /// <summary><see cref="Clean"/>, with an empty result turned into null.</summary>
    public static string? CleanOrNull(string? value)
    {
        var clean = Clean(value);
        return string.IsNullOrEmpty(clean) ? null : clean;
    }
}
