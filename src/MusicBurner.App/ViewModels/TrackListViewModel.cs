using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// Album header plus the editable track table over one <see cref="BurnProject"/> (spec §6.1 points 2–3, §6.3).
/// Fill/apply/clear are one-off copies: no link remains between the rows afterwards.
/// </summary>
public sealed partial class TrackListViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly ImportService? _importer;

    /// <summary>Creates the table over <paramref name="project"/>.</summary>
    /// <param name="project">Project edited in place.</param>
    /// <param name="settings">Shared settings (CD-Text charset and language, initial silence, default pause).</param>
    /// <param name="importer">File import; null disables <see cref="Import"/>.</param>
    /// <param name="readEmbeddedCover">Reads a file's embedded front cover (album thumbnail); defaults to
    /// <see cref="CoverImage.ReadEmbedded"/>.</param>
    public TrackListViewModel(BurnProject project, AppSettings settings, ImportService? importer = null,
                              Func<string, byte[]?>? readEmbeddedCover = null)
    {
        Project = project;
        _settings = settings;
        _importer = importer;
        ExtraVisible = settings.ExtraDefault;
        Project.InitialSilenceSectors = settings.InitialSilenceSectors;
        Header = new AlbumHeaderViewModel(project.Disc, () => _settings.AsciiOnly,
                                          () => Project.Tracks.FirstOrDefault(t => !t.IsMissing)?.SourcePath, readEmbeddedCover);
        Header.FieldChanged += (_, f) =>
        {
            foreach (var r in Rows) r.Refresh(f);
            RaiseChanged();
        };
        Header.CoverChanged += (_, _) =>
        {
            foreach (var r in Rows) r.RefreshCover();
            RaiseChanged();
        };
        foreach (var t in project.Tracks) Rows.Add(CreateRow(t));
        Renumber();
        Localizer.Instance.LanguageChanged += (_, _) => RefreshAll();
    }

    /// <summary>The project being edited.</summary>
    public BurnProject Project { get; }

    /// <summary>Album header.</summary>
    public AlbumHeaderViewModel Header { get; }

    /// <summary>Rows in track order.</summary>
    public ObservableCollection<TrackRowViewModel> Rows { get; } = [];

    /// <summary>No tracks yet (the table shows a drop hint).</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Shows the Extra columns and header fields (spec §6.3).</summary>
    [ObservableProperty]
    private bool extraVisible;

    /// <summary>Album header message field span: 3 columns, or 1 when the Extra UPC/EAN field is shown.</summary>
    public int MessageColumnSpan => ExtraVisible ? 1 : 3;

    partial void OnExtraVisibleChanged(bool value) => OnPropertyChanged(nameof(MessageColumnSpan));

    /// <summary>Editing is locked (burn in progress).</summary>
    [ObservableProperty]
    private bool isLocked;

    /// <summary>Raised after any change of the project (tracks, order, metadata).</summary>
    public event EventHandler? Changed;

    /// <summary>CD-Text options from the settings.</summary>
    public CdTextOptions CdTextOptions => new(_settings.CdTextLanguage, _settings.AsciiOnly, _settings.CdTextCompat);

    /// <summary>Figures the LCD shows for the current project.</summary>
    public ProjectSummary Summary
    {
        get
        {
            var used = Project.Tracks.Count == 0 ? 0 : DiscLayoutBuilder.Build(Project).TotalSectors;
            var cdText = Project.Tracks.Count == 0 ? 0 : CdTextUsage.Percent(Project, CdTextOptions);
            return new ProjectSummary(Header.Get(CdTextField.Title), Header.Get(CdTextField.Performer), used,
                                      Project.Tracks.Count, cdText, Project.Tracks.Count(t => t.IsMissing));
        }
    }

    /// <summary>Imports files and folders and appends them (see <see cref="ImportService"/>).</summary>
    /// <returns>What was added and what was rejected.</returns>
    public ImportResult Import(IEnumerable<string> paths)
    {
        var importer = _importer ?? throw new InvalidOperationException("No import service.");
        importer.DefaultPauseSectors = _settings.PauseSectors;
        var result = importer.Import(paths, Rows.Count);
        AddImported(result);
        return result;
    }

    /// <summary>An import is running (<see cref="ImportAsync"/>); another one is refused.</summary>
    [ObservableProperty]
    private bool isImporting;

    /// <summary>
    /// Like <see cref="Import"/>, probing on a worker thread and appending on the caller's context. Returns null
    /// (nothing done) while another import runs or editing is locked; if a burn starts during the probe, the
    /// result is discarded.
    /// </summary>
    public async Task<ImportResult?> ImportAsync(IEnumerable<string> paths)
    {
        var importer = _importer ?? throw new InvalidOperationException("No import service.");
        if (IsImporting || IsLocked) return null;
        IsImporting = true;
        try
        {
            importer.DefaultPauseSectors = _settings.PauseSectors;
            var list = paths.ToList();
            var existing = Rows.Count;
            var result = await Task.Run(() => importer.Import(list, existing)).ConfigureAwait(true);
            if (IsLocked) return null;
            AddImported(result);
            return result;
        }
        finally
        {
            IsImporting = false;
        }
    }

    /// <summary>
    /// Some ISRC or the UPC/EAN is not valid: it stays in the table (with a warning) but is not burned.
    /// </summary>
    public bool HasInvalidCodes =>
        Header.UpcEan.HasWarning || Rows.Any(r => r.Isrc.HasWarning);

    /// <summary>
    /// Appends imported tracks. The first tracks of an empty project also set the empty album header fields
    /// from their tags (spec §7.1); a track value equal to the header value then inherits it (the track title
    /// is always kept as its own value).
    /// </summary>
    public void AddImported(ImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Added.Count == 0) return;

        if (Project.Tracks.Count == 0)
        {
            foreach (var (f, v) in result.DiscDefaults)
            {
                if (!string.IsNullOrWhiteSpace(v) && string.IsNullOrEmpty(Header.Get(f))) Header.Set(f, v);
            }
        }

        foreach (var t in result.Added)
        {
            foreach (var f in TrackRowViewModel.Fields)
            {
                if (f != CdTextField.Title && !InheritableValue.IsTrackOnly(f) && t.Own.TryGetValue(f, out var own)
                    && own is not null && own == Header.Get(f))
                {
                    t.Own[f] = null;
                }
            }

            Project.Tracks.Add(t);
            // What the file holds as shown now (album header defaults included): "Save tags" writes only changes.
            t.Imported ??= TagSaveService.Snapshot(Project, t);
            Rows.Add(CreateRow(t));
        }

        Renumber();
        RaiseChanged();
    }

    /// <summary>Copies the first selected row's value of <paramref name="f"/> to the other selected rows (Ctrl+D).
    /// An inheriting first row makes the others inherit too.</summary>
    public void FillDown(CdTextField f, IList<TrackRowViewModel> sel)
    {
        var rows = Ordered(sel);
        if (rows.Count < 2) return;
        var value = rows[0].GetOwn(f);
        Batch(() => { foreach (var r in rows.Skip(1)) r.SetOwn(f, value); });
    }

    /// <summary>Extra-column variant of <see cref="FillDown(CdTextField, IList{TrackRowViewModel})"/>.</summary>
    public void FillDown(string extraKey, IList<TrackRowViewModel> sel)
    {
        var rows = Ordered(sel);
        if (rows.Count < 2) return;
        var value = rows[0].GetExtra(extraKey);
        Batch(() => { foreach (var r in rows.Skip(1)) r.SetExtra(extraKey, value); });
    }

    /// <summary>Sets <paramref name="v"/> as the own value of every selected row; null or "" clears.</summary>
    public void ApplyToSelection(CdTextField f, string? v, IList<TrackRowViewModel> sel) =>
        Batch(() => { foreach (var r in Ordered(sel)) r.Set(f, v, explicitValue: true); });

    /// <summary>Extra-column variant of <see cref="ApplyToSelection(CdTextField, string?, IList{TrackRowViewModel})"/>.</summary>
    public void ApplyToSelection(string extraKey, string? v, IList<TrackRowViewModel> sel) =>
        Batch(() => { foreach (var r in Ordered(sel)) r.SetExtra(extraKey, v); });

    /// <summary>Copies the album performer as an own (explicit) value into the selected rows.</summary>
    public void CopyAlbumPerformer(IList<TrackRowViewModel> sel)
    {
        var album = Header.Get(CdTextField.Performer);
        if (string.IsNullOrEmpty(album)) return;
        Batch(() => { foreach (var r in Ordered(sel)) r.SetOwn(CdTextField.Performer, album); });
    }

    /// <summary>Clears the own value of <paramref name="f"/>: the rows inherit again.</summary>
    public void Clear(CdTextField f, IList<TrackRowViewModel> sel) =>
        Batch(() => { foreach (var r in Ordered(sel)) r.SetOwn(f, null); });

    /// <summary>Clears an Extra value in the selected rows.</summary>
    public void Clear(string extraKey, IList<TrackRowViewModel> sel) =>
        Batch(() => { foreach (var r in Ordered(sel)) r.SetExtra(extraKey, null); });

    /// <summary>Moves the track at <paramref name="from"/> to <paramref name="to"/> (0-based; the row order is the track order).</summary>
    public void Move(int from, int to)
    {
        if (from < 0 || from >= Rows.Count) throw new ArgumentOutOfRangeException(nameof(from));
        to = Math.Clamp(to, 0, Rows.Count - 1);
        if (from == to) return;
        var t = Project.Tracks[from];
        Project.Tracks.RemoveAt(from);
        Project.Tracks.Insert(to, t);
        // Remove + Insert rather than ObservableCollection.Move: the Avalonia DataGrid does not re-layout rows on a Move.
        var row = Rows[from];
        Rows.RemoveAt(from);
        Rows.Insert(to, row);
        Renumber();
        RaiseChanged();
    }

    /// <summary>Removes the selected tracks.</summary>
    public void Remove(IList<TrackRowViewModel> sel)
    {
        var rows = Ordered(sel);
        if (rows.Count == 0) return;
        foreach (var r in rows)
        {
            Project.Tracks.Remove(r.Item);
            Rows.Remove(r);
        }

        Renumber();
        RaiseChanged();
    }

    /// <summary>
    /// Replaces the edited project's content with <paramref name="source"/> (New / Open): disc values, tracks, dither seed
    /// and initial silence are copied into <see cref="Project"/>, which stays the same instance.
    /// </summary>
    public void ReplaceProject(BurnProject source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, Project)) return;
        Project.Disc.Values.Clear();
        foreach (var (k, v) in source.Disc.Values) Project.Disc.Values[k] = v;
        Project.Disc.Cover = source.Disc.Cover;
        Project.Tracks.Clear();
        Rows.Clear();
        foreach (var t in source.Tracks)
        {
            Project.Tracks.Add(t);
            Rows.Add(CreateRow(t));
        }

        Project.DitherSeed = source.DitherSeed;
        Project.InitialSilenceSectors = source.InitialSilenceSectors;
        Header.Refresh();
        Renumber();
        RaiseChanged();
    }

    /// <summary>
    /// "Locate…" for a missing file (spec §11.3): probes <paramref name="path"/> and points the row's track at it.
    /// The file is probed on a worker thread. Throws when it cannot be probed (the row stays missing).
    /// </summary>
    public async Task RelinkAsync(TrackRowViewModel row, string path)
    {
        ArgumentNullException.ThrowIfNull(row);
        var importer = _importer ?? throw new InvalidOperationException("No import service.");
        if (IsLocked || IsRelinking) return;
        IsRelinking = true;
        AudioInfo info;
        try
        {
            info = await Task.Run(() => importer.Probe(path)).ConfigureAwait(true);
        }
        finally
        {
            IsRelinking = false;
        }

        row.Item.SourcePath = Path.GetFullPath(path);
        row.Item.SourceFrames = info.Frames44k;
        row.Item.IsMissing = false;
        row.NotifySourceChanged();
        RaiseChanged();
    }

    /// <summary>
    /// "Add art…" in the album header: asks <paramref name="picker"/> for an image and sets it as the album cover (the
    /// tracks without their own cover inherit it). An unreadable file is not set (<see cref="CoverPickResult.Error"/>);
    /// a large or non-JPEG/PNG file is set with a <see cref="CoverPickResult.Warning"/>.
    /// </summary>
    public Task<CoverPickResult> PickAlbumCoverAsync(IImagePicker picker) =>
        PickCoverAsync(picker, Localizer.Instance["CoverPickAlbumTitle"], path => Header.SetCover(path));

    /// <summary>"…" in a track's cover cell: like <see cref="PickAlbumCoverAsync"/>, for the track's own cover.</summary>
    public Task<CoverPickResult> PickTrackCoverAsync(TrackRowViewModel row, IImagePicker picker)
    {
        ArgumentNullException.ThrowIfNull(row);
        return PickCoverAsync(picker, Localizer.Instance.Format("CoverPickTrackTitle", row.Number),
                              path => row.SetExtra(ExtraKeys.Cover, path));
    }

    /// <summary>Clears a track's own cover: it inherits the album cover again.</summary>
    public void ClearTrackCover(TrackRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!IsLocked) row.SetExtra(ExtraKeys.Cover, null);
    }

    /// <summary>"Remove" in the album header (see <see cref="AlbumHeaderViewModel.RemoveCover"/>).</summary>
    public void RemoveAlbumCover()
    {
        if (!IsLocked) Header.RemoveCover();
    }

    /// <summary>"Restore" in the album header: undoes "Remove".</summary>
    public void RestoreAlbumCover()
    {
        if (!IsLocked) Header.RestoreCover();
    }

    private async Task<CoverPickResult> PickCoverAsync(IImagePicker picker, string title, Action<string> apply)
    {
        ArgumentNullException.ThrowIfNull(picker);
        if (IsLocked) return CoverPickResult.Cancelled;
        var path = await picker.PickImageAsync(title).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path) || IsLocked) return CoverPickResult.Cancelled;
        path = Path.GetFullPath(path);
        var (error, warning) = CoverImage.Check(path);
        if (error is not null) return new CoverPickResult(false, path, error, null);
        apply(path);
        return new CoverPickResult(true, path, null, warning);
    }

    /// <summary>A "Locate…" probe runs (REC and eject wait for it).</summary>
    [ObservableProperty]
    private bool isRelinking;

    /// <summary>Some track's source file is missing (REC is blocked).</summary>
    public bool HasMissing => Project.Tracks.Any(t => t.IsMissing);

    /// <summary>Re-reads the settings (initial silence) and every cell (charset or language changed).</summary>
    public void RefreshAll()
    {
        Project.InitialSilenceSectors = _settings.InitialSilenceSectors;
        Header.Refresh();
        foreach (var r in Rows) r.Refresh();
        RaiseChanged();
    }

    private bool _batching;
    private bool _pendingChange;

    private void Batch(Action a)
    {
        _batching = true;
        try
        {
            a();
        }
        finally
        {
            _batching = false;
        }

        if (_pendingChange) RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (_batching)
        {
            _pendingChange = true;
            return;
        }

        _pendingChange = false;
        // The first track may have changed (its embedded cover is the thumbnail when no album cover is set).
        Header.RefreshCover();
        OnPropertyChanged(nameof(HasInvalidCodes));
        OnPropertyChanged(nameof(HasMissing));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<TrackRowViewModel> Ordered(IList<TrackRowViewModel> sel)
    {
        ArgumentNullException.ThrowIfNull(sel);
        return sel.Distinct().Where(Rows.Contains).OrderBy(Rows.IndexOf).ToList();
    }

    private TrackRowViewModel CreateRow(TrackItem t) => new(t, Project.Disc, () => _settings.AsciiOnly, _ => RaiseChanged());

    private void Renumber()
    {
        for (var i = 0; i < Rows.Count; i++) Rows[i].Number = i + 1;
        OnPropertyChanged(nameof(IsEmpty));
    }
}
