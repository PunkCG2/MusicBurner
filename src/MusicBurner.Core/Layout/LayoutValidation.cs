namespace MusicBurner.Core.Layout;

/// <summary>Kind of Red Book layout violation (blocks REC).</summary>
public enum LayoutIssueKind
{
    TooManyTracks,
    TrackTooShort,
    OverCapacity,
}

/// <summary>A layout violation; <paramref name="Track"/> is the 1-based track number when it applies to one track.</summary>
public sealed record LayoutIssue(LayoutIssueKind Kind, int? Track);

/// <summary>Checks Red Book limits: max 99 tracks, min 4 s (300 sectors) per track, lead-out within capacity.</summary>
public static class LayoutValidation
{
    /// <summary>Maximum tracks on an audio CD.</summary>
    public const int MaxTracks = 99;

    /// <summary>Minimum track length (index 1 to end) in sectors (4 s).</summary>
    public const int MinTrackSectors = 300;

    /// <summary>Returns all issues; empty when the layout can be burned on a disc of <paramref name="capacitySectors"/>.</summary>
    public static IReadOnlyList<LayoutIssue> Validate(DiscLayout l, long capacitySectors)
    {
        ArgumentNullException.ThrowIfNull(l);

        var issues = new List<LayoutIssue>();
        if (l.Tracks.Count > MaxTracks)
        {
            issues.Add(new LayoutIssue(LayoutIssueKind.TooManyTracks, null));
        }

        foreach (var t in l.Tracks)
        {
            if (t.EndLba - t.Index1Lba < MinTrackSectors)
            {
                issues.Add(new LayoutIssue(LayoutIssueKind.TrackTooShort, t.Number));
            }
        }

        if (l.LeadOutLba > capacitySectors)
        {
            issues.Add(new LayoutIssue(LayoutIssueKind.OverCapacity, null));
        }

        return issues;
    }
}
