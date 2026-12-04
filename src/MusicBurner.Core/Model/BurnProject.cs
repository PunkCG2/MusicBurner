namespace MusicBurner.Core.Model;

/// <summary>The whole disc to burn: disc metadata, ordered tracks and layout options.</summary>
public sealed class BurnProject
{
    /// <summary>Disc-level metadata.</summary>
    public DiscMetadata Disc { get; } = new();

    /// <summary>Tracks in burn order.</summary>
    public IList<TrackItem> Tracks { get; } = new List<TrackItem>();

    /// <summary>Digital silence at the start of track 1's index 1, in sectors (default 225 = 3 s).</summary>
    public int InitialSilenceSectors { get; set; } = 225;

    /// <summary>Seed for the dither noise generator (reproducible output).</summary>
    public int DitherSeed { get; set; }

    /// <summary>Effective value of <paramref name="f"/> for <paramref name="t"/>: own ?? disc ?? null
    /// (ISRC never inherits; disc-only fields always return the disc value).</summary>
    public string? Effective(TrackItem t, CdTextField f)
    {
        ArgumentNullException.ThrowIfNull(t);
        return InheritableValue.Resolve(t.Own, Disc.Values, f);
    }
}
