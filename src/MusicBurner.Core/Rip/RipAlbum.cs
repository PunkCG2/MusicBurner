namespace MusicBurner.Core.Rip;

/// <summary>Album-level names of a rip (rip design §5.1 header, §5.3 naming).</summary>
/// <param name="IsCompilation">When true the artist folder is <see cref="RipNaming.VariousArtists"/>, whatever <paramref name="AlbumArtist"/> says.</param>
/// <param name="DiscNumber">Position of this disc in the release (1-based), or null.</param>
/// <param name="DiscCount">Discs in the release; a "Disc N" subfolder is used only when greater than 1.</param>
public sealed record RipAlbum(
    string AlbumArtist,
    string Album,
    string? Year,
    string? Genre,
    bool IsCompilation,
    int? DiscNumber,
    int? DiscCount);

/// <summary>Names of one track to rip.</summary>
public sealed record RipTrackName(int Number, string Title, string Artist);

/// <summary>Localized fallbacks for empty values (rip design §5.3).</summary>
/// <param name="TrackFormat">Composite format for an empty title; <c>{0}</c> is the two-digit track number (e.g. "Track {0}").</param>
public sealed record RipNamingDefaults(string UnknownArtist, string UnknownAlbum, string TrackFormat);
