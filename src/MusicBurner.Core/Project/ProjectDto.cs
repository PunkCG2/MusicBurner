namespace MusicBurner.Core.Project;

/// <summary>On-disk shape of a <c>.mbproj</c> file (JSON, camelCase).</summary>
internal sealed class ProjectDto
{
    /// <summary>Format version; see <see cref="ProjectFile.CurrentVersion"/>.</summary>
    public int? Version { get; set; }

    public BurnSettingsSnapshot? Settings { get; set; }

    /// <summary><see cref="Model.BurnProject.InitialSilenceSectors"/>; absent keeps the model default (225).
    /// Authoritative over <c>settings.initialSilenceSectors</c>.</summary>
    public int? InitialSilenceSectors { get; set; }

    public int DitherSeed { get; set; }

    /// <summary>Disc values keyed by <see cref="Model.CdTextField"/> name. "" is an explicit empty value; null values are not written.</summary>
    public Dictionary<string, string>? Disc { get; set; }

    /// <summary>
    /// <see cref="Model.DiscMetadata.Cover"/>: album cover image path (stored like track paths), "" to remove the covers.
    /// Optional: absent in files written before it existed (no album cover).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DiscCover { get; set; }

    public List<TrackDto?>? Tracks { get; set; }
}

/// <summary>One track of a <c>.mbproj</c> file.</summary>
internal sealed class TrackDto
{
    /// <summary>Source path, relative to the project file's folder when possible, always with "/" separators.</summary>
    public string? Path { get; set; }

    public int PauseBeforeSectors { get; set; }

    /// <summary>
    /// Own values keyed by <see cref="Model.CdTextField"/> name. An absent key inherits from the disc;
    /// "" is an explicit empty value that overrides the disc.
    /// </summary>
    public Dictionary<string, string>? Own { get; set; }

    /// <summary>Extra (non-CD-Text) values, stored as-is (null values included).</summary>
    public Dictionary<string, string?>? Extra { get; set; }

    /// <summary>
    /// <see cref="Model.TrackItem.Imported"/>: tag values when the track entered the project. Optional (absent in
    /// files written before it existed; the app then takes the opened state as the snapshot).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TagSnapshotDto? Imported { get; set; }
}

/// <summary>On-disk shape of a <see cref="Model.TagSnapshot"/>; CD-Text keys are <see cref="Model.CdTextField"/> names.</summary>
internal sealed class TagSnapshotDto
{
    public Dictionary<string, string?>? CdText { get; set; }

    public Dictionary<string, string?>? Extra { get; set; }

    public Dictionary<string, string?>? Disc { get; set; }
}
