namespace MusicBurner.Core.Rip;

/// <summary>Tags written to one ripped track file (CD rip spec §6.3). Null or empty optional values are not written.</summary>
/// <param name="Title">Track title.</param>
/// <param name="Artist">Track artist.</param>
/// <param name="Album">Album title.</param>
/// <param name="AlbumArtist">Album artist.</param>
/// <param name="Year">Release year, digits only (e.g. "1999").</param>
/// <param name="Genre">Genre.</param>
/// <param name="TrackNumber">Track number, 1-based.</param>
/// <param name="TrackCount">Number of audio tracks on the disc.</param>
/// <param name="DiscNumber">Disc number within the set; null for a single disc.</param>
/// <param name="DiscCount">Number of discs in the set; null for a single disc.</param>
/// <param name="CoverPath">Path of the front cover image file.</param>
/// <param name="MusicBrainzReleaseId">MusicBrainz release MBID (MUSICBRAINZ_ALBUMID).</param>
/// <param name="MusicBrainzRecordingId">MusicBrainz recording MBID (MUSICBRAINZ_TRACKID).</param>
public sealed record RipTags(
    string Title,
    string Artist,
    string Album,
    string AlbumArtist,
    string? Year,
    string? Genre,
    int TrackNumber,
    int TrackCount,
    int? DiscNumber,
    int? DiscCount,
    string? CoverPath,
    string? MusicBrainzReleaseId,
    string? MusicBrainzRecordingId);

/// <summary>Writes <see cref="RipTags"/> to an encoded audio file.</summary>
public interface IRipTagger
{
    /// <summary>Writes <paramref name="tags"/> to the audio file at <paramref name="path"/>.</summary>
    void Write(string path, RipTags tags);
}
