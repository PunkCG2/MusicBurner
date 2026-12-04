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

/// <summary>Post-burn verification report (spec §9.5).</summary>
public sealed record VerifyReport(bool TocOk, CdTextVerify CdText, IReadOnlyList<TrackVerify> Tracks, int ReadOffsetSamples)
{
    /// <summary>True when the TOC matches, CD-Text is not a mismatch and every track verified.</summary>
    public bool Ok => TocOk && CdText is not CdTextVerify.Mismatch && Tracks.All(t => t.Ok);
}
