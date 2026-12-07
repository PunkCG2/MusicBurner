namespace MusicBurner.Optical.Rip;

/// <summary>How <see cref="SecureTrackRipper"/> reads a track.</summary>
/// <param name="OffsetSamples">
/// Drive read offset in samples, AccurateRip/EAC convention: file sample <c>i</c> = drive sample <c>i + offset</c>.
/// </param>
/// <param name="MaxRereads">Rereads per differing block before it is left unresolved (≥ 0).</param>
/// <param name="CacheBustSectors">
/// Sectors read and discarded to flush the drive cache, at a zone at least this many sectors away from the block
/// about to be read again (≥ 0). 0 disables the flush: a reread or the second pass of a short track may then be served
/// from the drive cache, so the cache guarantee is dropped, and this is not flagged
/// (<see cref="RipTrackResult.CacheFlushIncomplete"/> stays false).
/// </param>
public sealed record RipReadOptions(int OffsetSamples, int MaxRereads = 3, int CacheBustSectors = 2000);

/// <summary>Phase of a secure track read.</summary>
public enum RipPhase
{
    /// <summary>First pass: CRC32 per block, audio not kept.</summary>
    Read1,

    /// <summary>Second pass: audio written and compared with the first.</summary>
    Read2,

    /// <summary>Rereads of the blocks that differed.</summary>
    Reread,
}

/// <summary>Progress of one track.</summary>
/// <param name="Phase">Current phase.</param>
/// <param name="Attempt">Reread round (1…MaxRereads) in <see cref="RipPhase.Reread"/>; 0 in the two passes.</param>
/// <param name="Fraction">Fraction of the phase (or round) done, 0–1.</param>
public readonly record struct RipTrackProgress(RipPhase Phase, int Attempt, double Fraction);

/// <summary>Outcome of a secure track read.</summary>
/// <param name="Track">Track number.</param>
/// <param name="Suspect">
/// True when a block stayed unresolved (no two equal clean reads), unreadable sectors included, or when a needed cache
/// flush was incomplete (<paramref name="CacheFlushIncomplete"/>).
/// </param>
/// <param name="ResolvedBlocks">Differing blocks settled by a reread matching an earlier read.</param>
/// <param name="UnresolvedBlocks">Differing blocks left with their last reread.</param>
/// <param name="UnreadableSectors">Unreadable sectors (written as silence) in the audio kept.</param>
/// <param name="C2Sectors">Sectors with C2 error flags in the audio kept.</param>
/// <param name="SuspectLbas">
/// Drive LBAs of the doubtful sectors of unresolved blocks: those unreadable or with C2 flags in the last reread, or whose
/// data changed between reads; every sector of the block when none can be singled out. Ascending.
/// </param>
/// <param name="Crc32">CRC32 of the PCM written (the offset-corrected track).</param>
/// <param name="Rereads">Rereads done, all blocks together.</param>
/// <param name="CacheFlushIncomplete">
/// True when a cache flush the track needed (before read 2 of a short track, or before a reread round) could not read
/// <see cref="RipReadOptions.CacheBustSectors"/> sectors at that distance (disc too small): a match may have come from
/// the drive cache, so the track is suspect.
/// </param>
public sealed record RipTrackResult(int Track, bool Suspect, int ResolvedBlocks, int UnresolvedBlocks,
                                    int UnreadableSectors, int C2Sectors, IReadOnlyList<long> SuspectLbas, uint Crc32,
                                    int Rereads, bool CacheFlushIncomplete = false);
