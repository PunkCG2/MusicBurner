namespace MusicBurner.Optical;

/// <summary>Kind of loaded medium.</summary>
public enum MediaKind
{
    None,
    CdR,
    CdRw,
    Other,

    /// <summary>
    /// Profile 0008h (CD-ROM) with a readable audio TOC: a pressed audio CD or a finalized CD-R that the drive reports
    /// as CD-ROM. Always <see cref="MediaState.Closed"/>; it cannot be written.
    /// </summary>
    CdRom,
}

/// <summary>Recording state of the loaded medium.</summary>
public enum MediaState
{
    None,
    Blank,
    Appendable,
    Closed,
}

/// <summary>Medium and drive capabilities. <paramref name="LastLeadOutLba"/> bounds capacity; LBAs are signed.</summary>
/// <param name="TocLeadOutLba">
/// Lead-out LBA of the READ TOC (format 0) of a written disc whose TOC holds at least one audio track (its playing
/// length in sectors); 0 when the disc is blank, has no readable TOC or only data tracks.
/// </param>
public sealed record MediaInfo(MediaKind Kind, MediaState State, long LeadInStartLba, long LastLeadOutLba,
                               IReadOnlyList<int> WriteSpeedsX, bool CdTextCapable, bool TestWriteCapable, bool BufeCapable,
                               long TocLeadOutLba = 0)
{
    /// <summary>A closed CD (CD-R, CD-RW or CD-ROM profile) with a readable audio TOC.</summary>
    public bool ClosedAudio =>
        State == MediaState.Closed && TocLeadOutLba > 0 && Kind is MediaKind.CdR or MediaKind.CdRw or MediaKind.CdRom;
}
