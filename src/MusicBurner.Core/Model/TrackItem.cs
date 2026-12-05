namespace MusicBurner.Core.Model;

/// <summary>One track of the burn project.</summary>
public sealed class TrackItem
{
    /// <summary>Path of the source audio file.</summary>
    public required string SourcePath { get; set; }

    /// <summary>Length in 44.1 kHz frames after decoding/resampling.</summary>
    public long SourceFrames { get; set; }

    /// <summary>Own metadata values; a null or absent entry inherits from the disc.</summary>
    public IDictionary<CdTextField, string?> Own { get; } = new Dictionary<CdTextField, string?>();

    /// <summary>Non-CD-Text fields (year, comment, label, cover path, ...).</summary>
    public IDictionary<string, string?> Extra { get; } = new Dictionary<string, string?>();

    /// <summary>Pregap (index 0) silence in sectors before this track. Default 0; ignored on track 1.</summary>
    public int PauseBeforeSectors { get; set; }

    /// <summary>True if the source file could not be found.</summary>
    public bool IsMissing { get; set; }

    /// <summary>
    /// Tag values when the track entered the project (null: unknown, every non-empty value counts as changed).
    /// "Save tags to files" writes only the fields that differ from it.
    /// </summary>
    public TagSnapshot? Imported { get; set; }
}
