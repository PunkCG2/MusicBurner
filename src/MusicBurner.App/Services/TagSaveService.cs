using MusicBurner.App.Localization;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Services;

/// <summary>Result of <see cref="TagSaveService.SaveAll"/>.</summary>
/// <param name="Saved">Files written.</param>
/// <param name="Failed">Files that could not be written, with the reason.</param>
public sealed record TagSaveResult(int Saved, IReadOnlyList<(string Path, string Error)> Failed)
{
    /// <summary>Present files left untouched because none of their values changed.</summary>
    public int Unchanged { get; init; }
}

/// <summary>What "Save tags to files" would write to one file. An absent key leaves that tag untouched.</summary>
public sealed record TagFileChanges(
    TrackItem Track,
    IReadOnlyDictionary<CdTextField, string?> CdText,
    IReadOnlyDictionary<string, string?> Extra,
    IReadOnlyDictionary<DiscTagField, string?> Disc)
{
    /// <summary>Nothing to write.</summary>
    public bool IsEmpty => CdText.Count == 0 && Extra.Count == 0 && Disc.Count == 0;
}

/// <summary>The changes of every track, and the kinds of fields involved (for the confirmation dialog).</summary>
public sealed record TagSavePlan(IReadOnlyList<TagFileChanges> Files)
{
    /// <summary>Track CD-Text fields written to at least one file, in <see cref="TagSaveService.TrackFields"/> order.</summary>
    public IReadOnlyList<CdTextField> TrackFields =>
        TagSaveService.TrackFields.Where(f => Files.Any(x => x.CdText.ContainsKey(f))).ToList();

    /// <summary>Extra keys written to at least one file.</summary>
    public IReadOnlyList<string> ExtraKeys =>
        Files.SelectMany(x => x.Extra.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>Album fields written (only those the user changed in the header).</summary>
    public IReadOnlyList<DiscTagField> DiscFields =>
        TagSaveService.DiscFields.Select(d => d.Tag).Where(f => Files.Any(x => x.Disc.ContainsKey(f))).ToList();

    /// <summary>Image files embedded as covers (full paths, distinct, in track order): shown so the user sees what is read.</summary>
    public IReadOnlyList<string> CoverFiles =>
        Files.Where(f => !f.IsEmpty && !f.Track.IsMissing)
             .Select(f => f.Extra.TryGetValue(MusicBurner.Tags.ExtraKeys.Cover, out var c) ? c : null)
             .OfType<string>().Where(c => c.Length > 0)
             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Files with at least one change.</summary>
    public int FilesToWrite => Files.Count(f => !f.IsEmpty && !f.Track.IsMissing);

    /// <summary>Nothing would be written.</summary>
    public bool IsEmpty => FilesToWrite == 0;
}

/// <summary>
/// "Save tags to files" (spec §11.2): writes back into each source file, in its native tag format, only the values
/// that differ from what was imported for that file (<see cref="TrackItem.Imported"/>). A tag is never removed because
/// an album header field is empty; album values (title, album artist, genre, UPC/EAN) are written only when the user
/// changed them in the header. Unchanged fields (multi-valued ones included) are left exactly as they are. The UI asks
/// for confirmation first, listing the kinds of fields that will be written; this never runs on its own.
/// </summary>
public sealed class TagSaveService
{
    /// <summary>Track CD-Text fields written to the files.</summary>
    public static readonly IReadOnlyList<CdTextField> TrackFields =
        [CdTextField.Title, CdTextField.Performer, CdTextField.Songwriter, CdTextField.Composer, CdTextField.Arranger, CdTextField.Isrc];

    /// <summary>Extra keys edited in the table: written with their value, or removed when the user empties them.</summary>
    public static readonly IReadOnlyList<string> EditableExtra = [ExtraKeys.Year, ExtraKeys.Comment, ExtraKeys.Label];

    /// <summary>Album header fields and the disc tags they are written to.</summary>
    public static readonly IReadOnlyList<(CdTextField Header, DiscTagField Tag)> DiscFields =
    [
        (CdTextField.Title, DiscTagField.AlbumTitle),
        (CdTextField.Performer, DiscTagField.AlbumArtist),
        (CdTextField.Genre, DiscTagField.Genre),
        (CdTextField.UpcEan, DiscTagField.Upc),
    ];

    private readonly Action<string, IReadOnlyDictionary<CdTextField, string?>, IReadOnlyDictionary<string, string?>,
        IReadOnlyDictionary<DiscTagField, string?>?> _write;

    /// <summary>Creates the service; <paramref name="write"/> defaults to <see cref="TagWriter.Write"/>.</summary>
    public TagSaveService(Action<string, IReadOnlyDictionary<CdTextField, string?>, IReadOnlyDictionary<string, string?>,
        IReadOnlyDictionary<DiscTagField, string?>?>? write = null) => _write = write ?? TagWriter.Write;

    /// <summary>
    /// The current values of <paramref name="t"/> in <paramref name="p"/> as a snapshot: taken when tracks are imported
    /// (after the album header defaults) and when a project saved without snapshots is opened.
    /// </summary>
    public static TagSnapshot Snapshot(BurnProject p, TrackItem t)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(t);
        var cdText = TrackFields.ToDictionary(f => f, f => Empty(p.Effective(t, f)));
        var extra = t.Extra.ToDictionary(kv => kv.Key, kv => Empty(kv.Value), StringComparer.Ordinal);
        var disc = DiscFields.ToDictionary(d => d.Header, d => DiscValue(p, d.Header));
        return new TagSnapshot(cdText, extra, disc);
    }

    /// <summary>
    /// The snapshot after writing <paramref name="t"/>: <see cref="Snapshot"/> plus the cover the file now holds (the one
    /// just written, album cover included, "" when it was removed; otherwise the one recorded before), so saving again
    /// writes nothing.
    /// </summary>
    private static TagSnapshot Written(BurnProject p, TrackItem t, IReadOnlyDictionary<string, string?> written)
    {
        var snap = Snapshot(p, t);
        var cover = written.TryGetValue(ExtraKeys.Cover, out var w) ? w ?? "" : t.Imported?.ExtraValue(ExtraKeys.Cover);
        if (cover is null) return snap;
        var extra = new Dictionary<string, string?>(snap.Extra, StringComparer.Ordinal) { [ExtraKeys.Cover] = cover };
        return snap with { Extra = extra };
    }

    /// <summary>What <see cref="SaveAll"/> would write, per track.</summary>
    public static TagSavePlan Plan(BurnProject p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new TagSavePlan(p.Tracks.Select(t => Changes(p, t)).ToList());
    }

    /// <summary>
    /// Writes the changes of every present track of <paramref name="p"/>; missing files and write errors are reported,
    /// not thrown. A written track takes its new values as its snapshot (saving twice writes nothing the second time).
    /// </summary>
    public TagSaveResult SaveAll(BurnProject p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var saved = 0;
        var unchanged = 0;
        var failed = new List<(string, string)>();
        foreach (var changes in Plan(p).Files)
        {
            var t = changes.Track;
            if (t.IsMissing || !File.Exists(t.SourcePath))
            {
                failed.Add((t.SourcePath, Localizer.Instance["ImportFileNotFound"]));
                continue;
            }

            if (changes.IsEmpty)
            {
                unchanged++;
                continue;
            }

            if (changes.Extra.TryGetValue(ExtraKeys.Cover, out var cover) && !string.IsNullOrEmpty(cover)
                && CoverImage.Check(cover).Error is { } coverError)
            {
                // Checked before touching the file: a cover that cannot be read fails the file, nothing is written.
                failed.Add((t.SourcePath, coverError));
                continue;
            }

            try
            {
                _write(t.SourcePath, changes.CdText, changes.Extra, changes.Disc);
                t.Imported = Written(p, t, changes.Extra);
                saved++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed.Add((t.SourcePath, ex.Message));
            }
        }

        return new TagSaveResult(saved, failed) { Unchanged = unchanged };
    }

    /// <summary>
    /// Localized list of the kinds of fields <paramref name="plan"/> writes, one line for track fields and one for album
    /// fields (e.g. <c>Tracks: Title, Year</c> / <c>Album (every track): Genre</c>).
    /// </summary>
    public static string DescribeKinds(TagSavePlan plan, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        loc ??= Localizer.Instance;
        var track = plan.TrackFields.Select(f => loc["Col" + f])
                        .Concat(plan.ExtraKeys.Select(k => ExtraName(k, loc)))
                        .ToList();
        var album = plan.DiscFields.Select(f => loc["TagsField" + f]).ToList();
        var lines = new List<string>();
        if (track.Count > 0) lines.Add(loc.Format("TagsKindTrack", string.Join(", ", track)));
        if (album.Count > 0) lines.Add(loc.Format("TagsKindAlbum", string.Join(", ", album)));
        foreach (var cover in plan.CoverFiles) lines.Add(loc.Format("TagsCoverFrom", cover));
        return string.Join(Environment.NewLine, lines);
    }

    private static string ExtraName(string key, Localizer loc)
    {
        var name = key switch
        {
            ExtraKeys.Year => loc["ColYear"],
            ExtraKeys.Comment => loc["ColComment"],
            ExtraKeys.Label => loc["ColLabel"],
            ExtraKeys.Cover => loc["ColCover"],
            ExtraKeys.TrackNumber => loc["TagsFieldTrackNumber"],
            ExtraKeys.DiscNumber => loc["TagsFieldDiscNumber"],
            _ => key,
        };
        return name;
    }

    private static TagFileChanges Changes(BurnProject p, TrackItem t)
    {
        var snap = t.Imported;
        var cdText = new Dictionary<CdTextField, string?>();
        foreach (var f in TrackFields)
        {
            var now = Empty(p.Effective(t, f));
            if (now == snap?.TrackValue(f)) continue;
            if (now is not null)
            {
                cdText[f] = now;
            }
            else if (t.Own.TryGetValue(f, out var own) && own is not null)
            {
                // Explicitly emptied by the user (own value ""): remove the tag. A value that is empty only because the
                // album header is empty never removes anything.
                cdText[f] = null;
            }
        }

        var extra = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var k in EditableExtra)
        {
            // Extra values do not inherit: an emptied cell is the user's choice and removes the tag.
            var now = t.Extra.TryGetValue(k, out var v) ? Empty(v) : null;
            if (now != snap?.ExtraValue(k)) extra[k] = now;
        }

        // Other Extra keys (track/disc number, ...) only when set and changed.
        foreach (var (k, v) in t.Extra)
        {
            if (k != ExtraKeys.Cover && !EditableExtra.Contains(k) && Empty(v) is { } now && now != snap?.ExtraValue(k)) extra[k] = now;
        }

        // Cover: the track's own image, else the album cover. No cover set leaves the embedded pictures alone; the album
        // cover removed ("") removes the front cover once (the snapshot then holds "").
        if (CoverImage.Effective(p.Disc, t) is { } cover && cover != snap?.ExtraValue(ExtraKeys.Cover))
        {
            extra[ExtraKeys.Cover] = cover;
        }

        var disc = new Dictionary<DiscTagField, string?>();
        foreach (var (header, tag) in DiscFields)
        {
            // Only values the user changed in the header, and never a removal.
            if (DiscValue(p, header) is { } now && now != snap?.DiscValue(header)) disc[tag] = now;
        }

        return new TagFileChanges(t, cdText, extra, disc);
    }

    private static string? DiscValue(BurnProject p, CdTextField f) =>
        p.Disc.Values.TryGetValue(f, out var v) ? Empty(v) : null;

    private static string? Empty(string? v) => string.IsNullOrEmpty(v) ? null : v;
}
