namespace MusicBurner.Optical;

/// <summary>Kind of loaded medium.</summary>
public enum MediaKind
{
    None,
    CdR,
    CdRw,
    Other,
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
public sealed record MediaInfo(MediaKind Kind, MediaState State, long LeadInStartLba, long LastLeadOutLba,
                               IReadOnlyList<int> WriteSpeedsX, bool CdTextCapable, bool TestWriteCapable, bool BufeCapable);
