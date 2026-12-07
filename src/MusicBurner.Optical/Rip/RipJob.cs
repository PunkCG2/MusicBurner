using MusicBurner.Core.Rip;
using MusicBurner.Optical.Play;

namespace MusicBurner.Optical.Rip;

/// <summary>One track to rip.</summary>
/// <param name="Track">The audio track of the TOC.</param>
/// <param name="Path">
/// Final path of the encoded file. It is encoded and tagged as <c>&lt;stem&gt;.part&lt;ext&gt;</c> in the same folder
/// (<see cref="RipSession.PartPath"/>) and renamed to this path when done.
/// </param>
/// <param name="Tags">Tags written to the file.</param>
public sealed record RipTrackJob(TocTrack Track, string Path, RipTags Tags);

/// <summary>A whole rip: tracks in the order they are ripped, encoding, read offset, log.</summary>
/// <param name="Toc">The disc's TOC (the end of the audio area bounds the offset-corrected reads).</param>
/// <param name="Tracks">Tracks to rip, in order.</param>
/// <param name="Encode">Format and quality.</param>
/// <param name="OffsetSamples">Drive read offset in samples (AccurateRip/EAC convention).</param>
/// <param name="LogPath">Log file; its folder is created when missing.</param>
/// <param name="Header">What the log says about the app, drive, disc and names.</param>
public sealed record RipJob(DiscToc Toc, IReadOnlyList<RipTrackJob> Tracks, EncodeSettings Encode, int OffsetSamples,
                            string LogPath, RipLogHeader Header);

/// <summary>
/// Header fields of the rip log known before the rip (CD rip design §6.6). The C2 support, read offset, format and
/// quality are added by <see cref="RipSession"/> from what it detects and from the <see cref="RipJob"/>.
/// </summary>
/// <param name="AppVersion">Application version.</param>
/// <param name="Drive">Drive name (INQUIRY vendor and product).</param>
/// <param name="Firmware">Drive firmware revision.</param>
/// <param name="DiscId">MusicBrainz Disc ID.</param>
/// <param name="NameSource">Where the names came from (MusicBrainz, CD-Text, manual).</param>
/// <param name="ReleaseId">MusicBrainz release MBID when the names came from MusicBrainz.</param>
/// <param name="Destination">Album folder.</param>
public sealed record RipLogHeader(string AppVersion, string Drive, string Firmware, string DiscId, string NameSource,
                                  string? ReleaseId, string Destination);

/// <summary>State of one track during a rip.</summary>
public enum RipTrackState
{
    /// <summary>Not started.</summary>
    Waiting,

    /// <summary>First pass (checksums).</summary>
    Reading1,

    /// <summary>Second pass (audio kept and compared).</summary>
    Reading2,

    /// <summary>Rereads of the blocks that differed.</summary>
    Rereading,

    /// <summary>Encoding and tagging.</summary>
    Encoding,

    /// <summary>Done: every block matched.</summary>
    Matched,

    /// <summary>Done, but suspect (see <see cref="RipTrackResult.Suspect"/>).</summary>
    Suspect,

    /// <summary>Stopped (cancelled, disc lost or failed) while this track was in progress.</summary>
    Cancelled,
}

/// <summary>Progress of a rip.</summary>
/// <param name="Track">Track number.</param>
/// <param name="State">State of that track.</param>
/// <param name="TrackFraction">Fraction of the track done, 0–1.</param>
/// <param name="DiscFraction">Fraction of the whole rip done (by sectors), 0–1.</param>
/// <param name="Remaining">Estimated time left; null until it can be estimated.</param>
public readonly record struct RipProgress(int Track, RipTrackState State, double TrackFraction, double DiscFraction,
                                          TimeSpan? Remaining);

/// <summary>How a rip ended.</summary>
public enum RipOutcome
{
    /// <summary>Every track was ripped (some may be suspect).</summary>
    Completed,

    /// <summary>Stopped by the user.</summary>
    Cancelled,

    /// <summary>The disc was removed or changed.</summary>
    DiscLost,

    /// <summary>Any other error (<see cref="RipResult.Error"/>).</summary>
    Failed,
}

/// <summary>Outcome of a rip.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Tracks">Results of the tracks finished (file written), in order.</param>
/// <param name="LogPath">The log file.</param>
/// <param name="Error">
/// Error message: the failure of a <see cref="RipOutcome.Failed"/> rip, the lost disc of a
/// <see cref="RipOutcome.DiscLost"/> one; also, for any outcome, a log that could not be written. Null otherwise.
/// </param>
public sealed record RipResult(RipOutcome Outcome, IReadOnlyList<RipTrackResult> Tracks, string LogPath, string? Error);
