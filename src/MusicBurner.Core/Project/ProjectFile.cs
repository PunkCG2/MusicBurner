using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Project;

/// <summary>A <c>.mbproj</c> file could not be read (corrupt, unsupported version, invalid content).</summary>
public sealed class ProjectFileException : Exception
{
    public ProjectFileException(string message)
        : base(message)
    {
    }

    public ProjectFileException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Saves and loads <c>.mbproj</c> project files (spec §11.3).</summary>
/// <remarks>
/// JSON with <c>"version": 1</c>. Source paths are stored relative to the project file's folder with "/"
/// separators (absolute, still with "/", when no relative path exists, e.g. another drive).
/// Track <see cref="TrackItem.Own"/> entries that are null are not written (they inherit); "" is kept as an
/// explicit empty value. <see cref="TrackItem.SourceFrames"/> is not stored: it is recomputed on decode.
/// <see cref="BurnProject.InitialSilenceSectors"/> is authoritative: the snapshot's copy is overwritten with it
/// on save and on load. The album cover (<see cref="DiscMetadata.Cover"/>, optional <c>"discCover"</c>) is stored like
/// the source paths.
/// </remarks>
public static class ProjectFile
{
    /// <summary>Format version written by this build; newer files are rejected.</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Writes <paramref name="p"/> and <paramref name="s"/> to <paramref name="path"/> (atomically replaces an existing file).</summary>
    public static void Save(BurnProject p, BurnSettingsSnapshot s, string path)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var fullPath = Path.GetFullPath(path);
        var baseDir = Path.GetDirectoryName(fullPath)!;

        var dto = new ProjectDto
        {
            Version = CurrentVersion,
            // The project value is authoritative; keep the snapshot copy consistent with it.
            Settings = s with { InitialSilenceSectors = p.InitialSilenceSectors },
            InitialSilenceSectors = p.InitialSilenceSectors,
            DitherSeed = p.DitherSeed,
            Disc = NonNull(p.Disc.Values),
            DiscCover = string.IsNullOrEmpty(p.Disc.Cover) ? p.Disc.Cover : ToStoredPath(baseDir, p.Disc.Cover),
            Tracks = p.Tracks.Select(t => (TrackDto?)new TrackDto
            {
                Path = ToStoredPath(baseDir, t.SourcePath),
                PauseBeforeSectors = t.PauseBeforeSectors,
                Own = NonNull(t.Own),
                Extra = new Dictionary<string, string?>(t.Extra, StringComparer.Ordinal),
                Imported = t.Imported is { } snap
                    ? new TagSnapshotDto
                    {
                        CdText = snap.CdText.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.Ordinal),
                        Extra = new Dictionary<string, string?>(snap.Extra, StringComparer.Ordinal),
                        Disc = snap.Disc.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.Ordinal),
                    }
                    : null,
            }).ToList(),
        };

        var json = JsonSerializer.Serialize(dto, Options);
        var tmp = fullPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, fullPath, overwrite: true);
    }

    /// <summary>Reads a project. Tracks whose source file is missing get <see cref="TrackItem.IsMissing"/> = true.</summary>
    /// <exception cref="ProjectFileException">The file is not valid JSON, has no or a newer version, or has invalid content.</exception>
    public static (BurnProject Project, BurnSettingsSnapshot Settings) Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        var fullPath = Path.GetFullPath(path);
        var baseDir = Path.GetDirectoryName(fullPath)!;

        ProjectDto dto;
        try
        {
            // Check the version before binding, so a future format fails with a clear message.
            var node = JsonNode.Parse(File.ReadAllText(fullPath)) as JsonObject
                ?? throw new ProjectFileException($"'{path}' is not a MusicBurner project (expected a JSON object).");

            var version = node["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : (int?)null;
            if (version is null)
            {
                throw new ProjectFileException($"'{path}' is not a MusicBurner project (missing \"version\").");
            }

            if (version > CurrentVersion)
            {
                throw new ProjectFileException(
                    $"'{path}' uses project format version {version}, but this MusicBurner only supports up to version {CurrentVersion}. Update MusicBurner to open it.");
            }

            if (version < 1)
            {
                throw new ProjectFileException($"'{path}' has an invalid project format version {version}.");
            }

            dto = node.Deserialize<ProjectDto>(Options)!;
        }
        catch (JsonException ex)
        {
            throw new ProjectFileException($"'{path}' is not a valid MusicBurner project: {ex.Message}", ex);
        }

        var stored = dto.Settings ?? throw new ProjectFileException($"'{path}' has no \"settings\".");

        var project = new BurnProject { DitherSeed = dto.DitherSeed };
        if (dto.InitialSilenceSectors is { } silence)
        {
            project.InitialSilenceSectors = silence;
        }

        // The project value is authoritative over the snapshot copy.
        var settings = stored with { InitialSilenceSectors = project.InitialSilenceSectors };
        CopyFields(dto.Disc, project.Disc.Values, path);
        project.Disc.Cover = string.IsNullOrEmpty(dto.DiscCover) ? dto.DiscCover : FromStoredPath(baseDir, dto.DiscCover);

        foreach (var t in dto.Tracks ?? [])
        {
            if (t is null)
            {
                throw new ProjectFileException($"'{path}' has a null track entry.");
            }

            if (string.IsNullOrEmpty(t.Path))
            {
                throw new ProjectFileException($"'{path}' has a track without \"path\".");
            }

            var source = FromStoredPath(baseDir, t.Path);
            var item = new TrackItem
            {
                SourcePath = source,
                PauseBeforeSectors = t.PauseBeforeSectors,
                IsMissing = !File.Exists(source),
            };
            CopyFields(t.Own, item.Own, path);
            foreach (var (k, val) in t.Extra ?? [])
            {
                item.Extra[k] = val;
            }

            if (t.Imported is { } snap)
            {
                item.Imported = new TagSnapshot(
                    SnapshotFields(snap.CdText, path),
                    new Dictionary<string, string?>(snap.Extra ?? [], StringComparer.Ordinal),
                    SnapshotFields(snap.Disc, path));
            }

            project.Tracks.Add(item);
        }

        return (project, settings);
    }

    private static Dictionary<string, string> NonNull(IDictionary<CdTextField, string?> values) =>
        values.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value!, StringComparer.Ordinal);

    private static Dictionary<CdTextField, string?> SnapshotFields(Dictionary<string, string?>? from, string path)
    {
        var to = new Dictionary<CdTextField, string?>();
        foreach (var (name, value) in from ?? [])
        {
            if (!Enum.TryParse<CdTextField>(name, ignoreCase: false, out var field) || !Enum.IsDefined(field))
            {
                throw new ProjectFileException($"'{path}' has an unknown metadata field \"{name}\".");
            }

            to[field] = string.IsNullOrEmpty(value) ? null : value;
        }

        return to;
    }

    private static void CopyFields(Dictionary<string, string>? from, IDictionary<CdTextField, string?> to, string path)
    {
        foreach (var (name, value) in from ?? [])
        {
            if (!Enum.TryParse<CdTextField>(name, ignoreCase: false, out var field) || !Enum.IsDefined(field))
            {
                throw new ProjectFileException($"'{path}' has an unknown metadata field \"{name}\".");
            }

            if (value is not null)
            {
                to[field] = value;
            }
        }
    }

    private static string ToStoredPath(string baseDir, string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        var rel = Path.GetRelativePath(baseDir, full);
        return rel.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string FromStoredPath(string baseDir, string stored)
    {
        var native = stored.Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.IsPathRooted(native) ? native : Path.Combine(baseDir, native));
    }
}
