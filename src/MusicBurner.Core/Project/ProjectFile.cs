using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Project;

/// <summary>A <c>.mbproj</c> file could not be read (corrupt, unsupported version, invalid content).</summary>
public class ProjectFileException : Exception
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

/// <summary>
/// A <c>.mbproj</c> file refers to files on other computers (UNC paths such as <c>\\server\share\a.flac</c>). Nothing
/// was accessed yet: touching such a path makes Windows connect to that computer with the user's sign-in (it can
/// capture the NTLM hash), so the caller asks the user and loads again with <c>allowNetworkPaths: true</c>.
/// </summary>
public sealed class ProjectNetworkPathsException(string message, IReadOnlyList<string> hosts) : ProjectFileException(message)
{
    /// <summary>The computers the project refers to, distinct, in order of first use.</summary>
    public IReadOnlyList<string> Hosts { get; } = hosts;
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

    /// <summary>Most tracks a project may hold (the Red Book limit, as on import).</summary>
    public const int MaxTracks = Layout.LayoutValidation.MaxTracks;

    /// <summary>Upper bound of the initial silence and of the pauses read from a project (10 s, as in Options).</summary>
    public const int MaxSilenceSectors = 10 * 75;

    /// <summary>Most copies read from a project (as in Options).</summary>
    public const int MaxCopies = 99;

    /// <summary>
    /// Extra key of a track's own cover image path (same value as <c>MusicBurner.Tags.ExtraKeys.Cover</c>): stored like
    /// the source paths.
    /// </summary>
    public const string CoverKey = "Cover";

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
                Extra = StoreCover(baseDir, t.Extra),
                Imported = t.Imported is { } snap
                    ? new TagSnapshotDto
                    {
                        CdText = snap.CdText.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.Ordinal),
                        Extra = StoreCover(baseDir, snap.Extra),
                        Disc = snap.Disc.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value, StringComparer.Ordinal),
                    }
                    : null,
            }).ToList(),
        };

        var json = JsonSerializer.Serialize(dto, Options);
        var tmp = fullPath + ".tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, fullPath, overwrite: true);
        }
        finally
        {
            // A failed write (disk full) or move (target read-only or locked) must not leave a partial .tmp behind.
            IO.QuietFile.TryDelete(tmp);
        }
    }

    /// <summary>
    /// Reads a project. Tracks whose source file is missing get <see cref="TrackItem.IsMissing"/> = true. Numeric values
    /// are clamped to the ranges the app itself writes. Paths are checked before any of them is accessed: device paths
    /// (<c>\\.\</c>, <c>\\?\</c>) are rejected, and paths on other computers are accessed only with
    /// <paramref name="allowNetworkPaths"/> (paths on the share holding the project itself are always allowed).
    /// </summary>
    /// <exception cref="ProjectNetworkPathsException">The project refers to other computers and <paramref name="allowNetworkPaths"/> is false.</exception>
    /// <exception cref="ProjectFileException">The file is not valid JSON, has no or a newer version, or has invalid content.</exception>
    public static (BurnProject Project, BurnSettingsSnapshot Settings) Load(string path, bool allowNetworkPaths = false)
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
        var tracks = dto.Tracks ?? [];
        if (tracks.Count > MaxTracks)
        {
            throw new ProjectFileException($"'{path}' has {tracks.Count} tracks; an audio CD holds at most {MaxTracks}.");
        }

        var project = new BurnProject { DitherSeed = dto.DitherSeed };
        if (dto.InitialSilenceSectors is { } silence)
        {
            project.InitialSilenceSectors = Math.Clamp(silence, 0, MaxSilenceSectors);
        }

        // The project value is authoritative over the snapshot copy.
        var settings = stored with
        {
            InitialSilenceSectors = project.InitialSilenceSectors,
            DefaultPauseSectors = Math.Clamp(stored.DefaultPauseSectors, 0, MaxSilenceSectors),
            Copies = Math.Clamp(stored.Copies, 1, MaxCopies),
            SpeedX = Math.Max(0, stored.SpeedX),
        };
        CopyFields(dto.Disc, project.Disc.Values, path);
        var guard = new PathGuard(path, baseDir);
        project.Disc.Cover = string.IsNullOrEmpty(dto.DiscCover) ? dto.DiscCover : guard.Resolve(dto.DiscCover);

        foreach (var t in tracks)
        {
            if (t is null)
            {
                throw new ProjectFileException($"'{path}' has a null track entry.");
            }

            if (string.IsNullOrEmpty(t.Path))
            {
                throw new ProjectFileException($"'{path}' has a track without \"path\".");
            }

            var item = new TrackItem
            {
                SourcePath = guard.Resolve(t.Path),
                PauseBeforeSectors = Math.Clamp(t.PauseBeforeSectors, 0, MaxSilenceSectors),
            };
            CopyFields(t.Own, item.Own, path);
            foreach (var (k, val) in LoadCover(guard, t.Extra))
            {
                item.Extra[k] = val;
            }

            if (t.Imported is { } snap)
            {
                item.Imported = new TagSnapshot(
                    SnapshotFields(snap.CdText, path),
                    LoadCover(guard, snap.Extra),
                    SnapshotFields(snap.Disc, path));
            }

            project.Tracks.Add(item);
        }

        // Every path is known and checked before the first one is touched.
        if (guard.Hosts.Count > 0 && !allowNetworkPaths)
        {
            throw new ProjectNetworkPathsException(
                $"'{path}' refers to files on other computers: {string.Join(", ", guard.Hosts)}.", guard.Hosts);
        }

        foreach (var item in project.Tracks)
        {
            item.IsMissing = !File.Exists(item.SourcePath);
        }

        return (project, settings);
    }

    /// <summary>Copy of <paramref name="extra"/> with a non-empty <see cref="CoverKey"/> path stored like the source paths.</summary>
    private static Dictionary<string, string?> StoreCover(string baseDir, IEnumerable<KeyValuePair<string, string?>> extra)
    {
        var copy = new Dictionary<string, string?>(extra, StringComparer.Ordinal);
        if (copy.TryGetValue(CoverKey, out var cover) && !string.IsNullOrEmpty(cover))
        {
            copy[CoverKey] = ToStoredPath(baseDir, cover);
        }

        return copy;
    }

    /// <summary>Copy of <paramref name="extra"/> with a non-empty <see cref="CoverKey"/> path resolved and checked.</summary>
    private static Dictionary<string, string?> LoadCover(PathGuard guard, Dictionary<string, string?>? extra)
    {
        var copy = new Dictionary<string, string?>(extra ?? [], StringComparer.Ordinal);
        if (copy.TryGetValue(CoverKey, out var cover) && !string.IsNullOrEmpty(cover))
        {
            copy[CoverKey] = guard.Resolve(cover);
        }

        return copy;
    }

    /// <summary>
    /// Resolves stored paths without accessing them; rejects device paths and records the other computers they name.
    /// </summary>
    private sealed class PathGuard(string projectPath, string baseDir)
    {
        private readonly List<string> _hosts = [];

        /// <summary>The share holding the project (<c>\\server\share\</c>), or null when it is on a local drive.</summary>
        private readonly string? _ownShare = IsUnc(baseDir) ? Path.GetPathRoot(baseDir) : null;

        public IReadOnlyList<string> Hosts => _hosts;

        public string Resolve(string stored)
        {
            // Both separators count: Windows reads "//server/share" and a backslash UNC path alike.
            var raw = stored.Replace('\\', '/');
            if (raw.StartsWith("//./", StringComparison.Ordinal) || raw.StartsWith("//?/", StringComparison.Ordinal)
                || raw.StartsWith("/??/", StringComparison.Ordinal))
            {
                throw new ProjectFileException($"'{projectPath}' refers to a device path ('{stored}'), which is not allowed.");
            }

            string full;
            try
            {
                full = FromStoredPath(baseDir, stored);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ProjectFileException($"'{projectPath}' has an invalid path '{stored}'.", ex);
            }

            if (full.StartsWith(@"\\.\", StringComparison.Ordinal) || full.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                throw new ProjectFileException($"'{projectPath}' refers to a device path ('{stored}'), which is not allowed.");
            }

            var network = raw.StartsWith("//", StringComparison.Ordinal) || IsUnc(full);
            var onOwnShare = _ownShare is not null && IsUnc(full)
                             && full.StartsWith(_ownShare, StringComparison.OrdinalIgnoreCase);
            if (network && !onOwnShare)
            {
                var host = raw.StartsWith("//", StringComparison.Ordinal)
                    ? raw[2..].Split('/')[0]
                    : full[2..].Split('\\')[0];
                if (!_hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                {
                    _hosts.Add(host);
                }
            }

            return full;
        }

        private static bool IsUnc(string fullPath) => fullPath.StartsWith(@"\\", StringComparison.Ordinal);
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
