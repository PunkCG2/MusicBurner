using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Core.Metadata;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Rip;
using MusicBurner.Core.IO;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// Rip mode (CD rip design §5.1–§5.3, §6.5): the album header, the track table, the format and folder, and the rip
/// itself over an <see cref="IRipEngine"/>.
/// </summary>
/// <remarks>
/// <para>
/// Entering (or a disc change) reads the TOC, computes the MusicBrainz Disc ID (audio tracks only; on a CD-Extra the
/// lead-out is the end of the last audio track), reads the CD-Text and looks the disc up, CD-Text and lookup in
/// parallel. Names follow one priority: the user's edit &gt; MusicBrainz &gt; CD-Text &gt; empty. With a release
/// applied the CD-Text is not used at all; a late CD-Text only fills the fields nobody has edited.
/// </para>
/// <para>
/// Engine and lookup calls run off the UI thread (they are asynchronous) and their results are applied on the UI context
/// captured at construction (inline when there is none, as in tests). A <c>DriveMonitor.SuspendAsync</c> scope is held
/// while the TOC, the CD-Text or the rip use the drive, and released as soon as none does, also after Stop.
/// </para>
/// </remarks>
public sealed partial class RipViewModel : ObservableObject, IDisposable
{
    private const int SectorsPerSecond = 75;

    /// <summary>Bytes of PCM in one CD-DA sector.</summary>
    private const long RawSectorBytes = 2352;

    private static readonly IReadOnlyDictionary<(CdTextField, int), string> NoCdText =
        new Dictionary<(CdTextField, int), string>();

    private readonly IRipEngine _engine;
    private readonly IReleaseLookup _lookup;
    private readonly AppSettings _settings;
    private readonly RipLogFolder _logFolder;
    private readonly Func<Task<IDisposable>> _suspendMonitor;
    private readonly Localizer _loc;
    private readonly Action<string> _diagnostics;
    private readonly TimeProvider _time;
    private readonly Func<string, long?> _freeSpace;
    private readonly Func<RipJob, string?> _checkDestination;
    private readonly string _appVersion;
    private readonly Action? _saveSettings;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    /// <summary>Header fields the user edited (property names); never replaced by a source.</summary>
    private readonly HashSet<string> _edited = new(StringComparer.Ordinal);

    private RipDiscInfo? _info;
    private IReadOnlyDictionary<(CdTextField, int), string>? _cdText;
    private MbRelease? _release;
    private string _discId = "";
    private string _tocQuery = "";
    private bool _applying;
    private bool _releasesAreSuggestions;

    /// <summary>
    /// The rows and summary on screen are the result of the last rip: a reload that finds no disc (the eject after the
    /// rip, a lost disc) keeps them, read-only; the next disc's TOC or leaving Rip mode clears them.
    /// </summary>
    private bool _keepRipResult;

    private bool _driveBusy;
    private bool _entered;
    private bool _disposed;
    private int _generation;
    private int _ripId;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _ripCts;
    private int _driveOps;
    private bool _wantSuspended;
    private IDisposable? _monitorScope;
    private Task _monitorOp = Task.CompletedTask;
    private TaskCompletionSource? _driveIdle;

    /// <summary>Creates the model.</summary>
    /// <param name="engine">The rip's drive access.</param>
    /// <param name="lookup">MusicBrainz and the Cover Art Archive.</param>
    /// <param name="settings">Shared settings: folder, format and quality, read offsets, lookup and eject options.</param>
    /// <param name="logFolder">Where the rip logs go.</param>
    /// <param name="suspendMonitor">Opens a <c>DriveMonitor.SuspendAsync</c> scope.</param>
    /// <param name="loc">Localizer (the app instance by default).</param>
    /// <param name="diagnostics">Diagnostic log sink; <see cref="Trace"/> warnings by default.</param>
    /// <param name="time">Clock of the log file name (system clock by default).</param>
    /// <param name="freeSpace">Free bytes on the volume of a folder, null when unknown (the volume's by default).</param>
    /// <param name="appVersion">Version written to the log (the app's informational version by default).</param>
    /// <param name="saveSettings">Persists the settings after the folder or the format changes here.</param>
    /// <param name="checkDestination">Album folder write check before reading (<see cref="RipSession.CheckDestination"/> by default).</param>
    public RipViewModel(IRipEngine engine, IReleaseLookup lookup, AppSettings settings, RipLogFolder logFolder,
                        Func<Task<IDisposable>> suspendMonitor, Localizer? loc = null,
                        Action<string>? diagnostics = null, TimeProvider? time = null,
                        Func<string, long?>? freeSpace = null, string? appVersion = null, Action? saveSettings = null,
                        Func<RipJob, string?>? checkDestination = null)
    {
        _engine = engine;
        _lookup = lookup;
        _settings = settings;
        _logFolder = logFolder;
        _suspendMonitor = suspendMonitor;
        _loc = loc ?? Localizer.Instance;
        _diagnostics = diagnostics ?? (m => Trace.TraceWarning(m));
        _time = time ?? TimeProvider.System;
        _freeSpace = freeSpace ?? DiskSpace.AvailableBytes;
        _checkDestination = checkDestination ?? RipSession.CheckDestination;
        _appVersion = appVersion ?? BurnReportInfo.CurrentAppVersion;
        _saveSettings = saveSettings;
        _loc.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Asks whether to overwrite the listed files (once per rip); false cancels the rip.</summary>
    public event Func<IReadOnlyList<string>, Task<bool>>? ConfirmOverwrite;

    /// <summary>
    /// Asks the user to pick one of the releases: the chosen line (an edition, or "None (type the names)"), or null for
    /// Cancel.
    /// </summary>
    public event Func<ReleasePickRequest, Task<ReleasePick?>>? PickRelease;

    /// <summary>Asks the user for a cover image file (JPEG or PNG); null when cancelled.</summary>
    public event Func<Task<string?>>? PickCoverFile;

    /// <summary>Tracks of the disc (audio and data), in TOC order.</summary>
    public ObservableCollection<RipTrackRow> Rows { get; } = [];

    // --- Header ---

    /// <summary>Album artist.</summary>
    [ObservableProperty]
    private string albumArtist = "";

    /// <summary>Album title.</summary>
    [ObservableProperty]
    private string album = "";

    /// <summary>Release year.</summary>
    [ObservableProperty]
    private string year = "";

    /// <summary>Genre.</summary>
    [ObservableProperty]
    private string genre = "";

    /// <summary>Compilation: the files go under "Various Artists" and are named with the track artist.</summary>
    [ObservableProperty]
    private bool isCompilation;

    /// <summary>Position of this disc in the release ("Disc N of M"); null for a single disc.</summary>
    [ObservableProperty]
    private int? discNumber;

    /// <summary>Discs in the release; null (or 1) for a single disc.</summary>
    [ObservableProperty]
    private int? discCount;

    /// <summary>Front cover (JPEG or PNG bytes), or null.</summary>
    [ObservableProperty]
    private byte[]? coverBytes;

    /// <summary>Where the names come from.</summary>
    [ObservableProperty]
    private RipNameSource nameSource;

    /// <summary>Why MusicBrainz gave no names.</summary>
    [ObservableProperty]
    private LookupNote note;

    /// <summary>Releases of the last lookup (exact matches or TOC suggestions).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchCount))]
    private IReadOnlyList<MbRelease> releases = [];

    /// <summary>The release whose names are applied, or null.</summary>
    [ObservableProperty]
    private MbRelease? selectedRelease;

    /// <summary>Number of releases of the last lookup.</summary>
    public int MatchCount => Releases.Count;

    // --- Format and folder (bound to the settings) ---

    /// <summary>Output format.</summary>
    public RipFormat Format
    {
        get => _settings.RipFormat;
        set => SetSetting(_settings.RipFormat, value, v => _settings.RipFormat = v);
    }

    /// <summary>FLAC compression level 0–8.</summary>
    public int FlacLevel
    {
        get => _settings.FlacLevel;
        set => SetSetting(_settings.FlacLevel, value, v => _settings.FlacLevel = v);
    }

    /// <summary>MP3 rate control.</summary>
    public Mp3Mode Mp3Mode
    {
        get => _settings.Mp3Mode;
        set => SetSetting(_settings.Mp3Mode, value, v => _settings.Mp3Mode = v);
    }

    /// <summary>LAME VBR quality V0–V9.</summary>
    public int Mp3VbrQuality
    {
        get => _settings.Mp3VbrQuality;
        set => SetSetting(_settings.Mp3VbrQuality, value, v => _settings.Mp3VbrQuality = v);
    }

    /// <summary>MP3 CBR bit rate in kbit/s.</summary>
    public int Mp3CbrKbps
    {
        get => _settings.Mp3CbrKbps;
        set => SetSetting(_settings.Mp3CbrKbps, value, v => _settings.Mp3CbrKbps = v);
    }

    /// <summary>Base folder of the rips: the saved one, or the user's Music folder.</summary>
    public string Folder
    {
        get => string.IsNullOrWhiteSpace(_settings.RipFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
            : _settings.RipFolder;
        set => SetSetting(_settings.RipFolder, string.IsNullOrWhiteSpace(value) ? null : value,
                          v => _settings.RipFolder = v);
    }

    // --- State ---

    /// <summary>What is in the drive.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAudio))]
    private RipDiscState discState = RipDiscState.NoDisc;

    /// <summary>An audio disc is loaded.</summary>
    public bool HasAudio => DiscState == RipDiscState.Audio;

    /// <summary>The TOC is being read or the disc looked up.</summary>
    [ObservableProperty]
    private bool isLoading;

    /// <summary>The CD-Text is being read.</summary>
    [ObservableProperty]
    private bool isReadingCdText;

    /// <summary>A rip is running.</summary>
    [ObservableProperty]
    private bool isRipping;

    /// <summary>Why RIP is disabled although an audio disc is loaded (the disc number of a multi-disc release), or null.</summary>
    public string? RipBlockedReason =>
        DiscCount is > 1 && (DiscNumber is not { } n || n < 1 || n > DiscCount)
            ? _loc.Format("RipDiscNumberRequired", DiscCount)
            : null;

    /// <summary>
    /// RIP is enabled: audio disc loaded, nothing reading it (a superseded TOC or CD-Text read that cannot be cancelled
    /// included), names valid.
    /// </summary>
    public bool CanRip =>
        HasAudio && !IsLoading && !IsReadingCdText && !IsRipping && !_driveBusy && RipBlockedReason is null;

    /// <summary>Fraction of the whole rip done, 0–1.</summary>
    [ObservableProperty]
    private double discFraction;

    /// <summary>Estimated time left of the rip, or null.</summary>
    [ObservableProperty]
    private TimeSpan? remaining;

    /// <summary>Track being ripped, 0 when none.</summary>
    [ObservableProperty]
    private int currentTrack;

    /// <summary>End of the last rip: <c>RIP OK · 12/12</c>, <c>RIP · 11 OK · 1 ⚠</c>, cancelled...; empty otherwise.</summary>
    [ObservableProperty]
    private string summary = "";

    /// <summary>One-line notice (no space, invalid folder, cover problem, failure), or null.</summary>
    [ObservableProperty]
    private string? message;

    /// <summary>Enters Rip mode: reads the disc and looks it up.</summary>
    public async Task EnterAsync()
    {
        if (_disposed) return;
        _entered = true;
        ApplyOptions(); // the options may have changed folder and format
        await LoadAsync();
    }

    /// <summary>
    /// The settings changed in Options (folder, format, quality): the Rip bar reads them again. The window calls it
    /// whenever the settings change, in Rip mode or not.
    /// </summary>
    public void ApplyOptions()
    {
        if (_disposed) return;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Leaves Rip mode: stops a rip (waiting for it to end), abandons the load and releases the monitor.</summary>
    public async Task LeaveAsync()
    {
        _entered = false;
        _generation++;
        _loadCts?.Cancel();
        _ripCts?.Cancel();
        if (RipCommand.ExecutionTask is { } rip)
        {
            try
            {
                await rip;
            }
            catch (Exception ex)
            {
                Log($"Rip ended with an error while leaving: {ex.Message}");
            }
        }

        _keepRipResult = false; // entering again starts from a clean table
        IsLoading = false;
        IsReadingCdText = false;
        SyncMonitor();
    }

    /// <summary>
    /// Completes when the rip no longer uses the drive: no TOC read (a superseded one included), CD-Text read or rip
    /// in progress. Already complete when idle. The window awaits it after <see cref="LeaveAsync"/> before handing the
    /// drive to the player or the burner.
    /// </summary>
    public Task WhenDriveIdleAsync()
    {
        if (_driveOps == 0 || _disposed) return Task.CompletedTask;
        return (_driveIdle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    /// <summary>The drive's medium changed: reloads the disc (ignored while ripping or outside Rip mode).</summary>
    public async Task OnMediaChangedAsync()
    {
        if (!_entered || _disposed || IsRipping) return;
        await LoadAsync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _entered = false;
        _generation++;
        _loc.LanguageChanged -= OnLanguageChanged;
        foreach (var choice in (_flacQualityChoices ?? []).Concat(_mp3QualityChoices ?? [])) choice.Dispose();
        var load = _loadCts;
        _loadCts = null;
        load?.Cancel();
        load?.Dispose();
        _ripCts?.Cancel(); // the rip disposes its own source when the engine returns
        _wantSuspended = false; // a pending acquire releases its scope when it completes
        var scope = _monitorScope;
        _monitorScope = null;
        scope?.Dispose();
        ReleaseDriveIdle();
    }

    // --- Commands ---

    /// <summary>Rips the disc: validates names, folder and space, asks before overwriting, then rips.</summary>
    [RelayCommand(CanExecute = nameof(CanRip))]
    private async Task RipAsync()
    {
        if (!CanRip || _info is not { } info) return;
        Message = null;
        var gen = _generation;
        var folder = Folder;
        if (!Path.IsPathFullyQualified(folder))
        {
            Message = _loc["RipFolderInvalid"];
            return;
        }

        var cover = CoverBytes;
        var coverPath = cover is { Length: > 0 }
            ? Path.Combine(Path.GetTempPath(), $"MusicBurner-cover-{Guid.NewGuid():N}{(IsPng(cover) ? ".png" : ".jpg")}")
            : null;
        RipJob job;
        try
        {
            job = BuildJob(info, folder, coverPath);
        }
        catch (Exception ex) when (ex is PathTooLongException or ArgumentException)
        {
            Log($"Rip names rejected: {ex.Message}");
            Message = _loc["RipFolderInvalid"];
            return;
        }

        if (SpaceProblem(job, folder) is { } noSpace)
        {
            Message = noSpace;
            return;
        }

        // Before any track is read: an unwritable folder would otherwise fail only after track 1 was read twice.
        if (_checkDestination(job) is { } notWritable)
        {
            Log($"Rip folder not writable: {notWritable}");
            Message = _loc.Format("RipFolderNotWritable", notWritable);
            return;
        }

        var existing = RipSession.ExistingFiles(job);
        if (existing.Count > 0 && !await ConfirmOverwriteAsync(existing)) return;
        if (gen != _generation || _disposed || !CanRip) return; // the disc changed while asking

        var audioRows = Rows.Where(r => !r.IsData).ToList();
        var ripId = ++_ripId;
        var cts = _ripCts = new CancellationTokenSource();
        IsRipping = true;
        foreach (var row in audioRows)
        {
            row.State = RipTrackState.Waiting;
            row.Fraction = 0;
            row.Detail = "";
            row.LastResult = null;
            UpdateStateText(row);
        }

        Summary = "";
        DiscFraction = 0;
        Remaining = null;
        CurrentTrack = 0;
        _driveOps++;
        SyncMonitor();
        RipResult result;
        try
        {
            if (coverPath is not null && !TryWriteCover(coverPath, cover!))
            {
                job = job with { Tracks = job.Tracks.Select(t => t with { Tags = t.Tags with { CoverPath = null } }).ToList() };
            }

            await _monitorOp;
            result = await _engine.RipAsync(job, new UiProgress(this, ripId), cts.Token);
        }
        catch (Exception ex)
        {
            Log($"Rip failed: {ex}");
            result = new RipResult(RipOutcome.Failed, [], job.LogPath, ex.Message);
        }
        finally
        {
            DeleteQuietly(coverPath);
            _ripCts = null;
            cts.Dispose(); // the engine has returned: nothing holds its token any more
            _driveOps--;
            IsRipping = false;
            SyncMonitor();
        }

        ApplyResult(result, audioRows);
        if (result.Outcome == RipOutcome.Completed && _settings.EjectWhenDone && !_disposed)
        {
            await EjectCoreAsync();
        }
        else if (result.Outcome == RipOutcome.DiscLost && _entered && !_disposed)
        {
            // A lost disc may still be in the drive (06/28 medium changed, 06/29 reset): the monitor then sees no
            // change, so the drive is read once more. With no disc this shows NO DISC and keeps the result on screen.
            // Not awaited: the rip command ends now (a release picker the reload may open does not hold it).
            _ = ReloadAfterDiscLostAsync();
        }
    }

    private async Task ReloadAfterDiscLostAsync()
    {
        try
        {
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Log($"Reload after a lost disc failed: {ex.Message}");
        }
    }

    /// <summary>Stops the rip: the track in progress is discarded, finished tracks are kept.</summary>
    [RelayCommand(CanExecute = nameof(IsRipping))]
    private void Stop() => _ripCts?.Cancel();

    /// <summary>Ejects the disc (not while ripping).</summary>
    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task EjectAsync()
    {
        if (!CanEject()) return;
        await EjectCoreAsync();
    }

    /// <summary>Not while ripping, nor while a TOC or CD-Text read uses the drive.</summary>
    private bool CanEject() => !IsRipping && !_driveBusy;

    /// <summary>Looks the disc up again (also when the automatic lookup is off).</summary>
    [RelayCommand(CanExecute = nameof(CanLookUp))]
    private async Task LookUpAgainAsync()
    {
        if (!CanLookUp() || _loadCts is not { } cts) return;
        var gen = _generation;
        IsLoading = true;
        try
        {
            await LookupAsync(gen, automatic: false, cts.Token);
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }
    }

    private bool CanLookUp() => HasAudio && !IsRipping && !IsLoading;

    /// <summary>Applies <paramref name="release"/> (from the picker); null is "None": back to the CD-Text names.</summary>
    [RelayCommand(CanExecute = nameof(CanChooseRelease))]
    private async Task ChooseReleaseAsync(MbRelease? release)
    {
        if (!CanChooseRelease() || _loadCts is not { } cts) return;
        Note = release is null ? LookupNote.UserNone : LookupNote.None;
        await ApplyReleaseAsync(release, _generation, cts.Token);
    }

    /// <summary>
    /// "Change…": opens the release picker again over the releases of the last lookup, the applied one preselected.
    /// Cancel keeps the applied release and its cover; the "None" line drops them.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanChangeRelease))]
    private async Task ChangeReleaseAsync()
    {
        if (!CanChangeRelease()) return;
        var gen = _generation;
        var pick = await AskReleaseAsync(new ReleasePickRequest(Releases, _release, _releasesAreSuggestions));
        if (gen != _generation || _disposed || pick is null) return;
        await ChooseReleaseAsync(pick.Release);
    }

    private bool CanChangeRelease() => CanChooseRelease() && Releases.Count > 0;

    /// <summary>Not while loading: the automatic lookup may have its own picker open.</summary>
    private bool CanChooseRelease() => CanEditNames() && !IsLoading;

    /// <summary>Chooses a cover image file (JPEG or PNG).</summary>
    [RelayCommand(CanExecute = nameof(CanEditNames))]
    private async Task PickCoverAsync()
    {
        if (PickCoverFile is not { } pick) return;
        string? path;
        try
        {
            path = await pick();
        }
        catch (Exception ex)
        {
            Log($"Cover picker failed: {ex.Message}");
            return;
        }

        if (string.IsNullOrEmpty(path) || _disposed) return;
        var (error, warning) = CoverImage.Check(path, _loc);
        if (error is not null)
        {
            Message = error;
            return;
        }

        if (CoverImage.ReadFile(path) is not { } bytes)
        {
            Message = _loc.Format("CoverUnreadable", Path.GetFileName(path), _loc["ImportFileNotFound"]);
            return;
        }

        _edited.Add(nameof(CoverBytes));
        CoverBytes = bytes;
        Message = warning;
    }

    /// <summary>Removes the cover (no image is written to the files).</summary>
    [RelayCommand(CanExecute = nameof(CanEditNames))]
    private void RemoveCover()
    {
        _edited.Add(nameof(CoverBytes));
        CoverBytes = null;
    }

    private bool CanEditNames() => HasAudio && !IsRipping;

    // --- Loading ---

    private async Task LoadAsync()
    {
        // A newer load supersedes an older one; the older one's results are ignored (generation). The old source is
        // cancelled before it is disposed, so its token (still held by the old load's calls) stays cancelled.
        var old = _loadCts;
        old?.Cancel();
        old?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;
        var gen = ++_generation;
        if (_keepRipResult)
        {
            // The last rip's rows and summary stay until a disc's TOC replaces them; nothing can rip them meanwhile.
            _info = null;
            _discId = "";
            _tocQuery = "";
        }
        else
        {
            ResetDisc();
        }

        DiscState = RipDiscState.Loading;
        IsLoading = true;
        _driveOps++;
        SyncMonitor();
        var audio = false;
        try
        {
            await _monitorOp;
            var info = await _engine.LoadAsync(ct);
            if (gen != _generation || _disposed) return;
            ApplyDisc(info);
            audio = HasAudio;

            // Started before the TOC read releases its drive operation, so the monitor stays suspended in between.
            if (audio) _ = ReadCdTextAsync(gen, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log($"Rip TOC read failed: {ex.Message}");
            if (gen == _generation) DiscState = RipDiscState.NoDisc;
        }
        finally
        {
            _driveOps--;
            SyncMonitor();
            if (gen == _generation && !audio) IsLoading = false;
        }

        if (!audio) return;
        try
        {
            await LookupAsync(gen, automatic: true, ct);
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }
    }

    private async Task ReadCdTextAsync(int gen, CancellationToken ct)
    {
        IsReadingCdText = true;
        _driveOps++;
        SyncMonitor();
        try
        {
            await _monitorOp;
            var text = await _engine.ReadCdTextAsync(ct);
            if (gen != _generation || _disposed) return;
            _cdText = text;
            ApplyNames();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log($"Rip CD-Text read failed: {ex.Message}");
        }
        finally
        {
            _driveOps--;
            if (gen == _generation) IsReadingCdText = false;
            SyncMonitor();
        }
    }

    private async Task LookupAsync(int gen, bool automatic, CancellationToken ct)
    {
        if (automatic && !_settings.MusicBrainzLookup)
        {
            Note = LookupNote.Disabled;
            return;
        }

        if (_discId.Length == 0)
        {
            Note = LookupNote.NoMatch;
            return;
        }

        LookupResult result;
        try
        {
            result = await _lookup.LookupAsync(_discId, _tocQuery, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log($"MusicBrainz lookup failed: {ex.Message}");
            result = new LookupResult(LookupStatus.Offline, []);
        }

        if (gen != _generation || _disposed) return;
        if (result.Status is LookupStatus.Offline or LookupStatus.Busy)
        {
            Log($"MusicBrainz lookup: {result.Status} (Busy: 429/503/5xx also on the retry; Offline: network error or timeout).");
        }

        if (result.Releases.Count == 0 && _release is not null)
        {
            // A manual lookup that found nothing (offline, busy, no match) keeps the release already applied and its cover.
            Note = NoteFor(result.Status);
            return;
        }

        Releases = result.Releases;
        _releasesAreSuggestions = result.Status == LookupStatus.Suggestions;
        MbRelease? chosen = null;
        var note = LookupNote.None;
        switch (result.Status)
        {
            case LookupStatus.Found when result.Releases.Count == 1:
                chosen = result.Releases[0];
                break;
            case LookupStatus.Found or LookupStatus.Suggestions when result.Releases.Count > 0:
                // Several exact matches, or TOC suggestions (never applied without the user). Cancel is "None",
                // except on a manual lookup with a release applied: that one stays, with its cover.
                var pick = await AskReleaseAsync(new ReleasePickRequest(result.Releases, _release, _releasesAreSuggestions));
                if (gen != _generation || _disposed) return;
                if (pick is null && _release is not null) return;
                chosen = pick?.Release;
                note = chosen is null ? LookupNote.UserNone : LookupNote.None;
                break;
            default:
                note = NoteFor(result.Status);
                break;
        }

        Note = note;
        await ApplyReleaseAsync(chosen, gen, ct);
    }

    private static LookupNote NoteFor(LookupStatus status) => status switch
    {
        LookupStatus.Offline => LookupNote.Offline,
        LookupStatus.Busy => LookupNote.Busy,
        _ => LookupNote.NoMatch,
    };

    /// <summary>The user's pick, or null for Cancel (also with no picker, or when it fails).</summary>
    private async Task<ReleasePick?> AskReleaseAsync(ReleasePickRequest request)
    {
        if (PickRelease is not { } pick) return null;
        try
        {
            return await pick(request);
        }
        catch (Exception ex)
        {
            Log($"Release picker failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Applies the names of <paramref name="release"/> (or drops them for null) and fetches its cover.</summary>
    private async Task ApplyReleaseAsync(MbRelease? release, int gen, CancellationToken ct)
    {
        _release = release;
        SelectedRelease = release;
        ApplyNames();
        if (_edited.Contains(nameof(CoverBytes))) return;
        CoverBytes = null;
        if (release is not { HasFrontCover: true }) return;

        byte[]? bytes;
        try
        {
            bytes = await _lookup.GetFrontCoverAsync(release.Id, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log($"Cover download failed: {ex.Message}");
            return;
        }

        if (gen != _generation || _disposed || !ReferenceEquals(_release, release) || _edited.Contains(nameof(CoverBytes)))
        {
            return;
        }

        CoverBytes = bytes;
    }

    // --- Names ---

    private void ResetDisc()
    {
        _keepRipResult = false;
        _releasesAreSuggestions = false;
        _applying = true;
        try
        {
            _info = null;
            _cdText = null;
            _release = null;
            _discId = "";
            _tocQuery = "";
            _edited.Clear();
            Rows.Clear();
            AlbumArtist = "";
            Album = "";
            Year = "";
            Genre = "";
            IsCompilation = false;
            DiscNumber = null;
            DiscCount = null;
            CoverBytes = null;
            Releases = [];
            SelectedRelease = null;
            Note = LookupNote.None;
            Summary = "";
            Message = null;
            DiscFraction = 0;
            Remaining = null;
            CurrentTrack = 0;
        }
        finally
        {
            _applying = false;
        }

        UpdateNameSource();
    }

    private void ApplyDisc(RipDiscInfo info)
    {
        var toc = info.Toc;
        if (_keepRipResult)
        {
            if (toc.Tracks.Count == 0)
            {
                DiscState = RipDiscState.NoDisc; // no disc: the last rip's result stays on screen
                return;
            }

            ResetDisc(); // a disc: its tracks replace the result
        }

        _info = info;
        foreach (var t in toc.Tracks)
        {
            var row = new RipTrackRow { Number = t.Number, IsData = !t.IsAudio, Length = Mmss(t.EndLba - t.StartLba) };
            row.PropertyChanged += OnRowPropertyChanged;
            Rows.Add(row);
        }

        var audio = toc.AudioTracks;
        if (audio.Count > 0)
        {
            // Tracks from the first one through the last audio track: trailing data tracks (CD-Extra) are excluded
            // (MusicBrainz "Disc ID Calculation"); a leading data track (mixed mode, data track 1) stays in with its
            // own offset. The lead-out is the end of the last audio track: the disc lead-out, or on a CD-Extra the
            // data track start minus 11 400 (TocTrack.EndLba).
            var lastAudio = audio[^1];
            var included = toc.Tracks.TakeWhile(t => t.Number <= lastAudio.Number).ToList();
            var first = included[0].Number;
            var last = lastAudio.Number;
            var leadOut = lastAudio.EndLba;
            var starts = included.Select(t => t.StartLba).ToList();
            try
            {
                _discId = DiscId.Compute(first, last, leadOut, starts);
                _tocQuery = DiscId.TocQuery(first, last, leadOut, starts);
            }
            catch (ArgumentException ex)
            {
                Log($"Disc ID not computable from this TOC: {ex.Message}");
            }
        }

        DiscState = toc.Tracks.Count == 0 ? RipDiscState.NoDisc
            : audio.Count > 0 ? RipDiscState.Audio
            : RipDiscState.NotAudio;
        ApplyNames();
    }

    /// <summary>
    /// Sets every field the user has not edited from the best source: the applied release, else the CD-Text, else
    /// empty ("Track NN" for titles).
    /// </summary>
    private void ApplyNames()
    {
        var r = _release;
        var cd = _cdText ?? NoCdText;
        string Cd(CdTextField field, int track) =>
            cd.TryGetValue((field, track), out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : "";

        _applying = true;
        try
        {
            if (!_edited.Contains(nameof(AlbumArtist))) AlbumArtist = r is null ? Cd(CdTextField.Performer, 0) : r.Artist;
            if (!_edited.Contains(nameof(Album))) Album = r is null ? Cd(CdTextField.Title, 0) : r.Title;
            if (!_edited.Contains(nameof(Year))) Year = r is null ? "" : YearOf(r.Date) ?? "";
            // MusicBrainz releases carry no genre: the CD-Text one is used under either source.
            if (!_edited.Contains(nameof(Genre))) Genre = Cd(CdTextField.Genre, 0);
            if (!_edited.Contains(nameof(IsCompilation))) IsCompilation = r?.IsVariousArtists ?? false;
            if (!_edited.Contains(nameof(DiscCount))) DiscCount = r is { DiscCount: > 1 } ? r.DiscCount : null;
            if (!_edited.Contains(nameof(DiscNumber))) DiscNumber = r is { DiscCount: > 1 } ? r.DiscNumber : null;

            var mbTracks = MbTracksByNumber(Rows.Where(row => !row.IsData).Select(row => row.Number).ToList());
            foreach (var row in Rows)
            {
                if (row.IsData)
                {
                    row.SetNames(_loc["PlayDataTrack"], "");
                    continue;
                }

                var mb = mbTracks.GetValueOrDefault(row.Number);
                var title = r is null ? Cd(CdTextField.Title, row.Number) : mb?.Title ?? "";
                var artist = r is null ? Cd(CdTextField.Performer, row.Number) : mb?.Artist ?? "";
                row.SetNames(title.Length > 0 ? title : Placeholder(row.Number), artist);
            }
        }
        finally
        {
            _applying = false;
        }

        UpdateNameSource();
    }

    /// <summary>
    /// The applied release's track for each audio track number (<paramref name="audioNumbers"/>, disc order): by
    /// number when every audio track has a MusicBrainz track of that number (a leading data track listed as track 1
    /// included), else by position. Empty without a release.
    /// </summary>
    private Dictionary<int, MbTrack> MbTracksByNumber(IReadOnlyList<int> audioNumbers)
    {
        var map = new Dictionary<int, MbTrack>();
        if (_release is not { } r) return map;
        var mb = r.Tracks.OrderBy(t => t.Number).ToList();
        var byNumber = new Dictionary<int, MbTrack>();
        foreach (var t in mb) byNumber.TryAdd(t.Number, t);
        var lineUp = audioNumbers.All(byNumber.ContainsKey);
        for (var i = 0; i < audioNumbers.Count; i++)
        {
            var n = audioNumbers[i];
            if (lineUp) map[n] = byNumber[n];
            else if (i < mb.Count) map[n] = mb[i];
        }

        return map;
    }

    private void UpdateNameSource()
    {
        var cd = _cdText ?? NoCdText;
        var hasCdText = cd.Any(kv => kv.Key.Item1 is CdTextField.Title or CdTextField.Performer or CdTextField.Genre
                                     && !string.IsNullOrWhiteSpace(kv.Value));
        NameSource = _release is not null ? RipNameSource.MusicBrainz
            : hasCdText ? RipNameSource.CdText
            : HasUserEdits ? RipNameSource.Manual
            : RipNameSource.None;
    }

    private bool HasUserEdits => _edited.Count > 0 || Rows.Any(r => r.TitleEdited || r.ArtistEdited);

    private void MarkEdited(string property)
    {
        if (_applying) return;
        _edited.Add(property);
        UpdateNameSource();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_applying && e.PropertyName is nameof(RipTrackRow.Title) or nameof(RipTrackRow.Artist)) UpdateNameSource();
        if (sender is RipTrackRow row && row.Number == CurrentTrack) NotifyLcd(); // its pass, percentage or names
    }

    partial void OnAlbumArtistChanged(string value) => MarkEdited(nameof(AlbumArtist));

    partial void OnAlbumChanged(string value) => MarkEdited(nameof(Album));

    partial void OnYearChanged(string value) => MarkEdited(nameof(Year));

    partial void OnGenreChanged(string value) => MarkEdited(nameof(Genre));

    partial void OnIsCompilationChanged(bool value) => MarkEdited(nameof(IsCompilation));

    partial void OnDiscNumberChanged(int? value)
    {
        MarkEdited(nameof(DiscNumber));
        RefreshCommands();
    }

    partial void OnDiscCountChanged(int? value)
    {
        MarkEdited(nameof(DiscCount));
        RefreshCommands();
    }

    partial void OnDiscStateChanged(RipDiscState value) => RefreshCommands();

    partial void OnIsLoadingChanged(bool value) => RefreshCommands();

    partial void OnIsReadingCdTextChanged(bool value) => RefreshCommands();

    partial void OnIsRippingChanged(bool value) => RefreshCommands();

    partial void OnReleasesChanged(IReadOnlyList<MbRelease> value) => RefreshCommands();

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(RipBlockedReason));
        OnPropertyChanged(nameof(CanRip));
        RipCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        EjectCommand.NotifyCanExecuteChanged();
        LookUpAgainCommand.NotifyCanExecuteChanged();
        ChooseReleaseCommand.NotifyCanExecuteChanged();
        ChangeReleaseCommand.NotifyCanExecuteChanged();
        PickCoverCommand.NotifyCanExecuteChanged();
        RemoveCoverCommand.NotifyCanExecuteChanged();
    }

    // --- Rip job ---

    private RipNamingDefaults Defaults() =>
        new(_loc["RipUnknownArtist"], _loc["RipUnknownAlbum"], _loc["RipTrackN"]);

    private string Placeholder(int track) => _loc.Format("RipTrackN", track.ToString("D2", CultureInfo.InvariantCulture));

    private RipAlbum CurrentAlbum() =>
        new(AlbumArtist.Trim(), Album.Trim(), NullIfEmpty(Year), NullIfEmpty(Genre), IsCompilation, DiscNumber, DiscCount);

    private RipJob BuildJob(RipDiscInfo info, string folder, string? coverPath)
    {
        var d = Defaults();
        var album = CurrentAlbum();
        var ext = _settings.Encode.Extension;
        var tocTracks = info.Toc.AudioTracks.ToDictionary(t => t.Number);
        var rows = Rows.Where(r => !r.IsData && tocTracks.ContainsKey(r.Number)).ToList();
        var mbTracks = MbTracksByNumber(rows.Select(r => r.Number).ToList());
        // "Track N of M" with the disc's track numbers: M is the last audio track's number (on a disc that starts
        // with a data track, track 3 of 3, not 3 of 2).
        var trackCount = rows.Count > 0 ? rows.Max(r => r.Number) : 0;
        var albumArtistTag = album.AlbumArtist.Length > 0 ? album.AlbumArtist
            : album.IsCompilation ? RipNaming.VariousArtists
            : d.UnknownArtist;
        var albumTag = album.Album.Length > 0 ? album.Album : d.UnknownAlbum;
        var year = YearOf(album.Year);

        var tracks = new List<RipTrackJob>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var title = row.Title.Trim();
            var artist = row.Artist.Trim();
            var path = RipNaming.TrackPath(folder, album, new RipTrackName(row.Number, title, artist.Length > 0 ? artist : album.AlbumArtist),
                                           ext, d);
            var tags = new RipTags(
                title.Length > 0 ? title : string.Format(CultureInfo.InvariantCulture, d.TrackFormat,
                                                         row.Number.ToString("D2", CultureInfo.InvariantCulture)),
                artist.Length > 0 ? artist : albumArtistTag,
                albumTag,
                albumArtistTag,
                year,
                album.Genre,
                row.Number,
                trackCount,
                album.DiscNumber,
                album.DiscCount,
                coverPath,
                _release?.Id,
                mbTracks.GetValueOrDefault(row.Number)?.RecordingId);
            tracks.Add(new RipTrackJob(tocTracks[row.Number], path, tags));
        }

        var logPath = RipNaming.LogPath(_logFolder.Resolve(), _time.GetLocalNow().DateTime, album, d);
        var header = new RipLogHeader(_appVersion, info.Drive, info.Firmware, _discId, NameSourceForLog(), _release?.Id,
                                      RipNaming.AlbumFolder(folder, album, d));
        return new RipJob(info.Toc, tracks, _settings.Encode, _settings.ReadOffsetFor(info.DriveKey), logPath, header);
    }

    private string NameSourceForLog()
    {
        var source = NameSource switch
        {
            RipNameSource.MusicBrainz => "MusicBrainz",
            RipNameSource.CdText => "CD-Text",
            RipNameSource.Manual => "Manual",
            _ => "None",
        };
        return NameSource is RipNameSource.MusicBrainz or RipNameSource.CdText && HasUserEdits
            ? source + " (edited)"
            : source;
    }

    private async Task<bool> ConfirmOverwriteAsync(IReadOnlyList<string> files)
    {
        // Never overwrite without asking: no handler is a "Cancel".
        if (ConfirmOverwrite is not { } confirm) return false;
        try
        {
            return await confirm(files);
        }
        catch (Exception ex)
        {
            Log($"Overwrite question failed: {ex.Message}");
            return false;
        }
    }

    private void ApplyResult(RipResult result, IReadOnlyList<RipTrackRow> rows)
    {
        if (_disposed) return;
        var done = result.Tracks.ToDictionary(t => t.Track);
        foreach (var row in rows)
        {
            if (done.TryGetValue(row.Number, out var r))
            {
                row.State = r.Suspect ? RipTrackState.Suspect : RipTrackState.Matched;
                row.Fraction = 1;
                row.LastResult = r;
                row.Detail = DetailOf(r);
            }
            else if (row.State != RipTrackState.Waiting)
            {
                // In progress when the rip stopped: its files were removed.
                row.State = RipTrackState.Cancelled;
                row.Detail = "";
            }

            UpdateStateText(row);
        }

        var suspect = result.Tracks.Count(t => t.Suspect);
        var ok = result.Tracks.Count - suspect;
        Summary = result.Outcome switch
        {
            RipOutcome.Completed when suspect == 0 => _loc.Format("RipSummaryOk", ok, rows.Count),
            RipOutcome.Completed => _loc.Format("RipSummarySuspect", ok, suspect),
            RipOutcome.Cancelled => _loc["RipSummaryCancelled"],
            RipOutcome.DiscLost => _loc["LcdNoDisc"],
            _ => _loc["RipSummaryFailed"],
        };
        Message = result.Outcome switch
        {
            RipOutcome.Failed => _loc.Format("RipFailed", result.Error ?? ""),
            RipOutcome.DiscLost => null,
            _ => result.Error, // the log could not be written
        };
        CurrentTrack = 0;
        Remaining = null;
        if (result.Outcome == RipOutcome.Completed) DiscFraction = 1;
        _keepRipResult = true; // until the next disc's TOC, or leaving Rip mode

        if (result.Outcome == RipOutcome.DiscLost)
        {
            // The disc is gone (design §6.5): no disc, the rows keep their states; the rip reads the drive once more.
            _generation++;
            _loadCts?.Cancel();
            _info = null;
            DiscState = RipDiscState.NoDisc;
        }
    }

    private void OnProgress(int ripId, RipProgress p)
    {
        if (_disposed || ripId != _ripId || !IsRipping) return;
        var row = Rows.FirstOrDefault(r => r.Number == p.Track && !r.IsData);
        if (row is not null)
        {
            row.State = p.State;
            row.Fraction = p.TrackFraction;
            if (p.State == RipTrackState.Matched) row.Detail = _loc["RipMatchedDetail"];
            UpdateStateText(row);
        }

        CurrentTrack = p.Track;
        DiscFraction = p.DiscFraction;
        Remaining = p.Remaining;
    }

    private void UpdateStateText(RipTrackRow row)
    {
        var pct = (int)Math.Clamp(Math.Floor(row.Fraction * 100 + 1e-9), 0, 100);
        row.StateText = row.State switch
        {
            RipTrackState.Waiting => _loc["RipStateWaiting"],
            RipTrackState.Reading1 => _loc.Format("RipStateRead", 1, pct),
            RipTrackState.Reading2 => _loc.Format("RipStateRead", 2, pct),
            RipTrackState.Rereading => _loc.Format("RipStateReread", pct),
            RipTrackState.Encoding => _loc["RipStateEncoding"],
            RipTrackState.Matched => _loc["RipStateMatched"],
            RipTrackState.Suspect => _loc["RipStateSuspect"],
            _ => _loc["RipStateCancelled"],
        };
    }

    /// <summary>Tooltip of a finished track: the doubtful sectors, the incomplete cache flush, or that the reads match.</summary>
    private string DetailOf(RipTrackResult r)
    {
        if (!r.Suspect) return _loc["RipMatchedDetail"];
        var parts = new List<string>(2);
        if (r.SuspectLbas.Count > 0 || r.UnreadableSectors > 0 || r.UnresolvedBlocks > 0)
        {
            parts.Add(_loc.Format("RipSuspectSectors", r.SuspectLbas.Count, r.UnreadableSectors));
        }

        if (r.CacheFlushIncomplete) parts.Add(_loc["RipSuspectCacheFlush"]);
        return string.Join(Environment.NewLine, parts);
    }

    private async Task EjectCoreAsync()
    {
        try
        {
            await _engine.EjectAsync();
        }
        catch (Exception ex)
        {
            Log($"Rip eject failed: {ex.Message}");
        }
    }

    // --- Language ---

    private void OnLanguageChanged(object? sender, EventArgs e) => Guarded(() => OnUi(() =>
    {
        if (_disposed) return;
        ApplyNames(); // placeholders and "Data"
        foreach (var row in Rows)
        {
            if (row.StateText.Length > 0) UpdateStateText(row);
            if (row.LastResult is { } r) row.Detail = DetailOf(r);
        }

        OnPropertyChanged(nameof(RipBlockedReason));
        NotifyLcd();
        Raise(nameof(SourceLabel)); // the quality labels follow the language themselves
    }));

    // --- Monitor coordination (design §6.5) ---

    /// <summary>Holds a monitor suspension while the TOC, the CD-Text or the rip use the drive. Operations run in order.</summary>
    private void SyncMonitor()
    {
        if (_driveOps == 0) ReleaseDriveIdle(); // every change of _driveOps ends here
        if (_driveBusy != _driveOps > 0)
        {
            _driveBusy = _driveOps > 0; // RIP and Eject wait for every drive read, a superseded one included
            if (!_disposed) RefreshCommands();
        }

        var want = !_disposed && _driveOps > 0;
        if (want == _wantSuspended) return;
        _wantSuspended = want;
        _monitorOp = ApplyMonitorAsync(_monitorOp);
    }

    private void ReleaseDriveIdle()
    {
        var idle = _driveIdle;
        _driveIdle = null;
        idle?.TrySetResult();
    }

    private async Task ApplyMonitorAsync(Task previous)
    {
        await previous; // never faults
        try
        {
            if (_wantSuspended && _monitorScope is null)
            {
                var scope = await _suspendMonitor();
                if (_wantSuspended) _monitorScope = scope;
                else scope.Dispose();
            }
            else if (!_wantSuspended && _monitorScope is { } scope)
            {
                _monitorScope = null;
                scope.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log($"Rip monitor suspension failed: {ex.Message}");
        }
    }

    // --- Helpers ---

    private void SetSetting<T>(T current, T value, Action<T> set, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        set(value);
        OnPropertyChanged(name);
        try
        {
            _saveSettings?.Invoke();
        }
        catch (Exception ex)
        {
            Log($"Settings save failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Why the rip does not fit, or null. The files need their estimated size in <paramref name="folder"/>; while a track
    /// is read its PCM goes to a temporary file in <see cref="Path.GetTempPath"/> (one track at a time, up to ~850 MB
    /// for an 80-minute track), so that volume also needs the longest track's PCM. On one volume both add up.
    /// </summary>
    private string? SpaceProblem(RipJob job, string folder)
    {
        var encoded = job.Encode.EstimateBytes(job.Tracks.Sum(t => t.Track.EndLba - t.Track.StartLba));
        var pcm = job.Tracks.Count == 0 ? 0 : job.Tracks.Max(t => t.Track.EndLba - t.Track.StartLba) * RawSectorBytes;
        var temp = Path.GetTempPath();
        var sameVolume = string.Equals(VolumeOf(temp), VolumeOf(folder), StringComparison.OrdinalIgnoreCase);
        var needed = sameVolume ? encoded + pcm : encoded;
        if (FreeSpace(folder) is { } free && free < needed) return _loc.Format("RipNoSpace", Size(needed), Size(free));
        if (!sameVolume && FreeSpace(temp) is { } tempFree && tempFree < pcm)
        {
            return _loc.Format("RipNoTempSpace", Size(pcm), Size(tempFree), temp);
        }

        return null;
    }

    private static string? VolumeOf(string path)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private long? FreeSpace(string folder)
    {
        try
        {
            return _freeSpace(folder);
        }
        catch (Exception ex)
        {
            Log($"Free space unknown for {folder}: {ex.Message}");
            return null;
        }
    }

    private bool TryWriteCover(string path, byte[] bytes)
    {
        try
        {
            File.WriteAllBytes(path, bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Temporary cover not written: {ex.Message}");
            DeleteQuietly(path);
            return false;
        }
    }

    private void DeleteQuietly(string? path)
    {
        if (QuietFile.TryDelete(path) is { } error) Log($"Temporary cover not deleted: {error}");
    }

    private static bool IsPng(byte[] b) => b.Length >= 4 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;

    /// <summary>The four-digit year at the start of <paramref name="date"/> (YYYY, YYYY-MM...), or null.</summary>
    private static string? YearOf(string? date)
    {
        if (date is null) return null;
        var s = date.Trim();
        return s.Length >= 4 && s[..4].All(char.IsAsciiDigit) ? s[..4] : null;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Size(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("N0", CultureInfo.InvariantCulture) + " MB";

    private void Log(string message)
    {
        try
        {
            _diagnostics(message);
        }
        catch
        {
            // The diagnostic sink must never break the rip.
        }
    }

    /// <summary>Runs <paramref name="a"/> and logs any exception instead of letting it reach the caller's thread.</summary>
    private void Guarded(Action a)
    {
        try
        {
            a();
        }
        catch (Exception ex)
        {
            Log($"RipViewModel handler failed: {ex}");
        }
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => Guarded(a), null);
    }

    private static string Mmss(long sectors)
    {
        var t = TimeSpan.FromTicks(Math.Max(0, sectors) * TimeSpan.TicksPerSecond / SectorsPerSecond);
        return ((int)t.TotalMinutes).ToString("00", CultureInfo.InvariantCulture) + ":"
               + t.Seconds.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>Engine progress (worker thread) applied on the UI context; ignored once that rip is over.</summary>
    private sealed class UiProgress(RipViewModel owner, int ripId) : IProgress<RipProgress>
    {
        public void Report(RipProgress value) => owner.Guarded(() => owner.OnUi(() => owner.OnProgress(ripId, value)));
    }
}
