using MusicBurner.Core.Model;

namespace MusicBurner.Tags;

/// <summary>Metadata read from one audio file, already mapped to CD-Text fields (spec §7.1).</summary>
/// <param name="CdText">Track-level CD-Text values (Title, Performer, Songwriter, Composer, Arranger, Genre, Isrc). Only non-empty values are present.</param>
/// <param name="Extra">Non-CD-Text values keyed by <see cref="ExtraKeys"/>. Only non-empty values are present.</param>
/// <param name="AlbumTitle">Album title (disc TITLE candidate).</param>
/// <param name="AlbumArtist">Album artist (disc PERFORMER candidate).</param>
/// <param name="Upc">UPC/EAN barcode (disc MCN candidate).</param>
/// <param name="RgTrackGain">ReplayGain track gain in dB.</param>
/// <param name="RgAlbumGain">ReplayGain album gain in dB.</param>
/// <param name="RgTrackPeak">ReplayGain track peak (linear, 1.0 = full scale).</param>
/// <param name="Cover">Front cover (or the first picture if none is marked front cover); null if there is no picture.</param>
public sealed record TrackTags(
    IReadOnlyDictionary<CdTextField, string> CdText,
    IReadOnlyDictionary<string, string> Extra,
    string? AlbumTitle,
    string? AlbumArtist,
    string? Upc,
    double? RgTrackGain,
    double? RgAlbumGain,
    double? RgTrackPeak,
    CoverArt? Cover = null);
