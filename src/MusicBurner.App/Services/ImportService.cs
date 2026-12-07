using MusicBurner.App.Localization;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Services;

/// <summary>Outcome of <see cref="ImportService.Import"/>.</summary>
/// <param name="Added">New tracks, in import order (not yet part of any project).</param>
/// <param name="Rejected">Files that could not be added, with the reason.</param>
public sealed record ImportResult(IReadOnlyList<TrackItem> Added, IReadOnlyList<(string Path, string Reason)> Rejected)
{
    /// <summary>
    /// Disc values suggested by the added tracks' tags (<see cref="DiscDefaults.FromTracks"/>): album title,
    /// album artist, genre and UPC/EAN. Null values mean "no suggestion".
    /// </summary>
    public IReadOnlyDictionary<CdTextField, string?> DiscDefaults { get; init; } = new Dictionary<CdTextField, string?>();
}

/// <summary>
/// Turns dropped or picked files and folders into <see cref="TrackItem"/>s (spec §6.3): each file is probed
/// (length) and its tags read (spec §7.1). Folders are walked recursively in natural name order
/// ("2.mp3" before "10.mp3") and only files with an audio extension are taken from them; files given
/// explicitly are always probed. The added tracks are then ordered by their disc and track number tags when every file
/// has them (and no two share a position); otherwise they keep the natural file-name order.
/// </summary>
public sealed partial class ImportService
{
    /// <summary>Extensions picked up when walking a folder.</summary>
    public static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".ogg", ".oga", ".opus", ".m4a", ".mp4", ".aac", ".wma",
        ".aif", ".aiff", ".ape", ".wv", ".mpc",
    };

    private readonly IAudioProbe _probe;
    private readonly Func<string, TrackTags> _readTags;

    /// <summary>Creates the service.</summary>
    /// <param name="probe">Audio probe.</param>
    /// <param name="readTags">Tag reader; defaults to <see cref="TagReader.Read"/>.</param>
    /// <param name="isLinkedFolder">Junction/symbolic-link check for subfolders; defaults to <see cref="IsLinkedFolder"/>.</param>
    public ImportService(IAudioProbe probe, Func<string, TrackTags>? readTags = null, Func<string, bool>? isLinkedFolder = null)
    {
        _probe = probe;
        _readTags = readTags ?? TagReader.Read;
        _isLink = isLinkedFolder ?? IsLinkedFolder;
    }

    private readonly Func<string, bool> _isLink;

    /// <summary>Probes one file with the service's probe (project open and "Locate…" relink).</summary>
    public AudioInfo Probe(string path) => _probe.Probe(path);

    /// <summary>Default pause before each new track, in sectors (from the burn defaults).</summary>
    public int DefaultPauseSectors { get; set; }

    /// <summary>Most tracks a CD can hold (Red Book).</summary>
    public const int MaxTracks = 99;

    /// <summary>
    /// Probes and reads every file in <paramref name="paths"/>. The given paths are taken in natural order;
    /// folders are expanded in natural order too. Files beyond <see cref="MaxTracks"/> (counting
    /// <paramref name="existingTracks"/>) are rejected without probing.
    /// </summary>
    public ImportResult Import(IEnumerable<string> paths, int existingTracks = 0)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var added = new List<TrackItem>();
        var tags = new List<TrackTags>();
        var rejected = new List<(string, string)>();
        var ordered = paths.OrderBy(p => p, NaturalComparer.Instance).ToList();
        string? firstOverflow = null;
        var overflow = 0;

        // Files are measured in parallel (each probe decodes the whole file), in batches no larger than the room left on
        // the disc: a file that fails does not take a place, so the next batch tries the files after it, in order.
        var files = Expand(ordered, rejected).ToList();
        var capacity = Math.Max(0, MaxTracks - existingTracks);
        var next = 0;
        while (next < files.Count && added.Count < capacity)
        {
            var batch = files.GetRange(next, Math.Min(capacity - added.Count, files.Count - next));
            next += batch.Count;
            foreach (var (file, info, error, t) in ParallelProbe.Map(batch, Read))
            {
                if (error is not null)
                {
                    rejected.Add((file, error));
                    continue;
                }

                added.Add(ToTrack(file, info!, t));
                tags.Add(t);
            }
        }

        if (next < files.Count)
        {
            // Files past the Red Book limit are counted, not probed, and reported once.
            firstOverflow = files[next];
            overflow = files.Count - next;
        }

        if (firstOverflow is not null)
        {
            rejected.Add((firstOverflow, Localizer.Instance.Format("ImportTooManyTracks", MaxTracks, overflow)));
        }

        added = OrderByTrackNumbers(added, tags);
        return new ImportResult(added, rejected) { DiscDefaults = new Dictionary<CdTextField, string?>(Tags.DiscDefaults.FromTracks(tags)) };
    }

    // Worker thread (several at once): probe, then tags. Never throws: a file that cannot be decoded gives its error.
    private (string File, AudioInfo? Info, string? Error, TrackTags Tags) Read(string file)
    {
        AudioInfo info;
        try
        {
            info = _probe.Probe(file);
        }
        catch (Exception ex)
        {
            return (file, null, ex.Message, NoTags());
        }

        try
        {
            return (file, info, null, _readTags(file));
        }
        catch (Exception)
        {
            // The audio is usable; it simply has no readable tags.
            return (file, info, null, NoTags());
        }
    }

    private static TrackTags NoTags() =>
        new(new Dictionary<CdTextField, string>(), new Dictionary<string, string>(), null, null, null, null, null, null);

    private TrackItem ToTrack(string file, AudioInfo info, TrackTags t)
    {
        var item = new TrackItem
        {
            SourcePath = Path.GetFullPath(file),
            SourceFrames = info.Frames44k,
            PauseBeforeSectors = DefaultPauseSectors,
        };
        foreach (var (field, value) in t.CdText)
        {
            // Disc-only fields (genre) go to the disc suggestions, not to the track.
            if (InheritableValue.IsDiscOnly(field) || string.IsNullOrWhiteSpace(value)) continue;
            // A valid ISRC is stored in its 12-character form; an invalid one is kept (the cell warns, it is not burned).
            item.Own[field] = field == CdTextField.Isrc && CodeValidation.TryNormalizeIsrc(value, out var isrc) ? isrc : value;
        }

        if (string.IsNullOrWhiteSpace(item.Own.TryGetValue(CdTextField.Title, out var title) ? title : null))
        {
            item.Own[CdTextField.Title] = TitleFromFileName(file);
        }

        foreach (var (key, value) in t.Extra)
        {
            if (!string.IsNullOrWhiteSpace(value)) item.Extra[key] = value;
        }

        return item;
    }

    /// <summary>
    /// Disc + track number order when every file has a track number tag (disc numbers count only when every file has
    /// one) and no two files share the same position; otherwise the natural file-name order is kept as is.
    /// </summary>
    private static List<TrackItem> OrderByTrackNumbers(List<TrackItem> added, List<TrackTags> tags)
    {
        if (added.Count < 2) return added;
        var tracks = tags.Select(t => Number(t, ExtraKeys.TrackNumber)).ToList();
        if (tracks.Any(n => n is null)) return added;
        var discs = tags.Select(t => Number(t, ExtraKeys.DiscNumber)).ToList();
        var useDisc = discs.All(n => n is not null);
        var keys = added.Select((t, i) => (Disc: useDisc ? discs[i]!.Value : 0, Track: tracks[i]!.Value, Index: i)).ToList();
        if (keys.Select(k => (k.Disc, k.Track)).Distinct().Count() != keys.Count) return added;
        return keys.OrderBy(k => k.Disc).ThenBy(k => k.Track).ThenBy(k => k.Index).Select(k => added[k.Index]).ToList();
    }

    /// <summary>Positive number of a track/disc tag (<c>3</c> or <c>3/12</c>), or null.</summary>
    private static int? Number(TrackTags t, string key)
    {
        if (!t.Extra.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        var head = raw.Split('/')[0].Trim();
        return int.TryParse(head, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
               && n > 0 ? n : null;
    }

    private IEnumerable<string> Expand(IEnumerable<string> paths, List<(string, string)> rejected)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                foreach (var f in WalkFolder(p, rejected)) yield return f;
            }
            else if (File.Exists(p))
            {
                yield return p;
            }
            else
            {
                rejected.Add((p, Localizer.Instance["ImportFileNotFound"]));
            }
        }
    }

    /// <summary>Track title for a file without a title tag: its name without extension and leading track number.</summary>
    public static string TitleFromFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var stripped = LeadingTrackNumber().Replace(name, "").Trim();
        return stripped.Length > 0 ? stripped : name;
    }

    // Only a number followed by a separator ("07 - ", "3. ", "01_", "2) ") is a track number: "99 Luftballons" stays.
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\d{1,3}\s*[-._)\]]+\s*")]
    private static partial System.Text.RegularExpressions.Regex LeadingTrackNumber();

    private IEnumerable<string> WalkFolder(string dir, List<(string, string)> rejected)
    {
        List<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(dir).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            rejected.Add((dir, ex.Message));
            yield break;
        }

        foreach (var e in entries.OrderBy(Path.GetFileName, NaturalComparer.Instance))
        {
            if (Directory.Exists(e))
            {
                // Junctions and symbolic links are not followed (they can loop or leave the dropped folder); other
                // reparse points such as OneDrive Files-On-Demand folders are ordinary folders and are walked.
                string? linkError;
                bool isLink;
                try
                {
                    isLink = _isLink(e);
                    linkError = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    isLink = true;
                    linkError = ex.Message;
                }

                if (isLink)
                {
                    rejected.Add((e, linkError ?? Localizer.Instance["ImportLinkSkipped"]));
                    continue;
                }

                foreach (var f in WalkFolder(e, rejected)) yield return f;
            }
            else if (AudioExtensions.Contains(Path.GetExtension(e)))
            {
                yield return e;
            }
        }
    }

    /// <summary>True for a junction or symbolic link (a folder with a link target).</summary>
    public static bool IsLinkedFolder(string path) => new DirectoryInfo(path).LinkTarget is not null;
}

/// <summary>Natural string order: digit runs compare by value ("2" &lt; "10"), the rest case-insensitively.</summary>
public sealed class NaturalComparer : IComparer<string?>
{
    /// <summary>Shared instance.</summary>
    public static NaturalComparer Instance { get; } = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = a.SequenceCompareTo(b);
                if (c != 0) return c;
                continue;
            }

            var cc = string.Compare(x, i, y, j, 1, StringComparison.OrdinalIgnoreCase);
            if (cc != 0) return cc;
            i++;
            j++;
        }

        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }
}
