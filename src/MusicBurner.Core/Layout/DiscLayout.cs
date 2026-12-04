namespace MusicBurner.Core.Layout;

/// <summary>Red Book position of one track. LBAs are signed; <paramref name="EndLba"/> is exclusive.
/// <paramref name="AudioFrameOffset"/> is the frame position of the track's source audio in the PCM image.</summary>
public sealed record TrackLayout(int Number, long Index0Lba, long Index1Lba, long EndLba,
                                 long AudioFrameOffset, string? Isrc);

/// <summary>Complete disc layout. LBA 0 = index 1 of track 1.</summary>
public sealed record DiscLayout(IReadOnlyList<TrackLayout> Tracks, long LeadOutLba, string? Mcn)
{
    /// <summary>Program-area sectors from LBA 0 to the lead-out.</summary>
    public long TotalSectors => LeadOutLba;
}
