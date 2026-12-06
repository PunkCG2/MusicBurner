using MusicBurner.Core.Model;

namespace MusicBurner.Optical;

/// <summary>Per-track verification result.</summary>
public sealed record TrackVerify(int Number, bool Ok, int DifferingSectors, int C2Errors, uint Crc32);

/// <summary>Result of comparing the burned CD-Text with the expected block.</summary>
public enum CdTextVerify
{
    Ok,
    Mismatch,
    NotVerifiable,
    Absent,
}

/// <summary>
/// Detail of the CD-Text read-back: how many times READ TOC format 5 was sent, how many 18-byte packs were expected,
/// how many came back with a valid CRC (after merging all reads) and how many had a bad CRC in every read, and the
/// fields that were missing or different (e.g. <c>Title/0</c>, <c>Performer/3</c>; track 0 = disc).
/// </summary>
/// <remarks>
/// Counts are over the sequence numbers (pack byte 2) of the burned block: <c>ValidPacks</c> = expected sequence
/// numbers received with a valid CRC and a usable header in at least one read; <c>BadCrcPacks</c> = expected sequence
/// numbers never received valid but received with a bad CRC at least once (the sequence byte of a bad pack is taken as
/// read). <c>ExpectedPacks − ValidPacks − BadCrcPacks</c> sequence numbers never came back at all. <c>Differences</c> is
/// empty when the text matches and holds at most 20 entries (the last one "+N more" when cut).
/// </remarks>
public sealed record CdTextCheck(int Reads, int ExpectedPacks, int ValidPacks, int BadCrcPacks, IReadOnlyList<string> Differences);

/// <summary>Post-burn verification report (spec §9.5).</summary>
public sealed record VerifyReport(bool TocOk, CdTextVerify CdText, IReadOnlyList<TrackVerify> Tracks, int ReadOffsetSamples)
{
    /// <summary>True when the TOC matches, CD-Text is not a mismatch and every track verified.</summary>
    public bool Ok => TocOk && CdText is not CdTextVerify.Mismatch && Tracks.All(t => t.Ok);

    /// <summary>How the audio was verified: every sector, or a sampling (<see cref="VerifyMode.Quick"/>).</summary>
    public VerifyMode Mode { get; init; } = VerifyMode.Full;

    /// <summary>Detail of the CD-Text read-back (null when CD-Text was absent or not verifiable).</summary>
    public CdTextCheck? CdTextDetail { get; init; }

    /// <summary>Track sectors planned for comparison (0 = not reported).</summary>
    public long SampledSectors { get; init; }

    /// <summary>Track sectors of the disc (0 = not reported).</summary>
    public long TotalSectors { get; init; }

    /// <summary>True when the verification was a sampling (<see cref="VerifyMode.Quick"/>).</summary>
    public bool Sampled => Mode == VerifyMode.Quick;

    /// <summary>Share of the audio compared, 0–1 (1 when not reported).</summary>
    public double Coverage => TotalSectors <= 0 ? 1 : Math.Clamp((double)SampledSectors / TotalSectors, 0, 1);
}
