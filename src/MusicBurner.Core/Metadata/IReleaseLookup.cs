namespace MusicBurner.Core.Metadata;

/// <summary>Looks up the names of an audio CD online (MusicBrainz and the Cover Art Archive, design §6.4).</summary>
public interface IReleaseLookup
{
    /// <summary>
    /// Looks up the disc by its MusicBrainz Disc ID and, if that finds nothing, by its TOC. Only the Disc ID and the
    /// TOC leave the machine. Never throws for network problems: they give <see cref="LookupStatus.Offline"/>, or
    /// <see cref="LookupStatus.Busy"/> when the service answered busy.
    /// Throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.
    /// </summary>
    /// <param name="discId">MusicBrainz Disc ID of the disc.</param>
    /// <param name="tocQuery">MusicBrainz TOC: first track, last track, lead-out and track offsets, separated by
    /// '+' (for example <c>1+12+267257+150+22767+...</c>).</param>
    /// <param name="ct">Cancellation.</param>
    Task<LookupResult> LookupAsync(string discId, string tocQuery, CancellationToken ct);

    /// <summary>Downloads the 500 px front cover of a release, or null if there is none or it cannot be fetched.
    /// Throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is cancelled.</summary>
    Task<byte[]?> GetFrontCoverAsync(string releaseId, CancellationToken ct);
}
