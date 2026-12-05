namespace MusicBurner.Core.Model;

/// <summary>Disc-level (album header) metadata.</summary>
public sealed class DiscMetadata
{
    /// <summary>Disc-level values; tracks inherit these unless they set their own.</summary>
    public IDictionary<CdTextField, string?> Values { get; } = new Dictionary<CdTextField, string?>();

    /// <summary>
    /// Album cover image (not CD-Text: it is only written to the source files' tags, never burned). Null: not set, the
    /// files keep their own pictures; a path: the front cover of every track without its own cover; "": remove the
    /// front cover from those tracks.
    /// </summary>
    public string? Cover { get; set; }
}
