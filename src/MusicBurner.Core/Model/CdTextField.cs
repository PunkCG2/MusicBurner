namespace MusicBurner.Core.Model;

/// <summary>CD-Text / Red Book metadata fields. <see cref="Isrc"/> is track-only; <see cref="UpcEan"/>, <see cref="Message"/> and <see cref="Genre"/> are disc-only.</summary>
public enum CdTextField
{
    Title,
    Performer,
    Songwriter,
    Composer,
    Arranger,
    Message,
    Genre,
    /// <summary>Track-level only.</summary>
    Isrc,
    /// <summary>Disc-level only (MCN).</summary>
    UpcEan,
}
