namespace MusicBurner.Core.Model;

/// <summary>Disc-level (album header) metadata.</summary>
public sealed class DiscMetadata
{
    /// <summary>Disc-level values; tracks inherit these unless they set their own.</summary>
    public IDictionary<CdTextField, string?> Values { get; } = new Dictionary<CdTextField, string?>();
}
