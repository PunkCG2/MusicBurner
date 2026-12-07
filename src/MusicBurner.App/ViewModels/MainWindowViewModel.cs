using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Optical;
using MusicBurner.Core.Model;

namespace MusicBurner.App.ViewModels;

/// <summary>Root view model of the single main window (spec §6.1).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private int _refreshGeneration;
    private int _appliedSpeedX;
    private CancellationTokenSource? _burnCts;

    /// <summary>Creates the view model and reads the current drive and medium.</summary>
    /// <param name="monitor">Drive monitor; without it, one over <paramref name="mediaInfo"/> is created (not polling).</param>
    /// <param name="burner">REC orchestration; null disables REC.</param>
    /// <param name="flags">Per-drive simulation flags (simulation hidden for a drive that ignored Test Write).</param>
    /// <param name="session">Project file document; null disables New/Open/Save.</param>
    /// <param name="tagSaver">"Save tags to files"; null disables it.</param>
    /// <param name="reports">Burn reports (one file per REC run); null writes none.</param>
    /// <param name="player">Play mode; null leaves Play mode empty (no disc, transport disabled).</param>
    /// <param name="rip">Rip mode; null leaves Rip mode empty.</param>
    public MainWindowViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives, LcdViewModel lcd,
                               ActionBarViewModel actionBar, ProjectSummary project,
                               IMediaInfoProvider? mediaInfo = null, TrackListViewModel? tracks = null,
                               DriveMonitor? monitor = null, BurnCoordinator? burner = null,
                               DriveFlags? flags = null, ProjectSession? session = null,
                               TagSaveService? tagSaver = null, BurnReportStore? reports = null,
                               PlayerViewModel? player = null, RipViewModel? rip = null)
    {
        Settings = settings;
        Store = store;
        Drives = drives;
        Lcd = lcd;
        ActionBar = actionBar;
        Project = project;
        MediaInfo = mediaInfo;
        Tracks = tracks;
        Monitor = monitor ?? (mediaInfo is null ? null : new DriveMonitor(new DriveMediaSource(drives, mediaInfo), settings));
        Burner = burner;
        Flags = flags;
        Session = session;
        TagSaver = tagSaver;
        Reports = reports;
        Player = player;
        Rip = rip;
        lcd.PlayFace = player;
        lcd.RipFace = rip;
        if (rip is not null)
        {
            rip.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(RipViewModel.IsRipping) or "")
                {
                    OnPropertyChanged(nameof(IsRipping));
                    OnPropertyChanged(nameof(CanSwitchMode));
                    OnPropertyChanged(nameof(IsDriveInUse));
                }
            };
        }

        _appliedSpeedX = settings.SpeedX;
        if (tracks is not null)
        {
            // The track table owns the project: its figures feed the LCD, and the Extra toggle and the
            // burn lock of the action bar apply to it.
            tracks.ExtraVisible = ActionBar.ExtraVisible;
            tracks.IsLocked = ActionBar.IsBurning;
            tracks.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(TrackListViewModel.IsImporting) or nameof(TrackListViewModel.IsRelinking)) UpdateBusy();
            };
            tracks.Changed += (_, _) =>
            {
                Project = tracks.Summary;
                OnPropertyChanged(nameof(WindowTitle));
            };
            Project = tracks.Summary;
        }

        if (session is not null)
        {
            session.PropertyChanged += (_, _) => OnPropertyChanged(nameof(WindowTitle));
        }

        Drives.DrivesChanged += (_, _) => OnUi(() => _ = RefreshMediaAsync());
        if (Monitor is not null) Monitor.MediaChanged += (_, snap) => OnUi(() => OnMonitorChanged(snap));
        ActionBar.PropertyChanged += OnActionBarChanged;
        Lcd.Copies = settings.Copies;
        Lcd.IsOperationActive = ActionBar.IsBurning;
        Lcd.PropertyChanged += OnLcdChanged;
        Localizer.Instance.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DriveStatus));
            OnPropertyChanged(nameof(WindowTitle));
        };
        RefreshLcd();
        _ = RefreshMediaAsync();
    }

    /// <summary>Current settings (shared instance).</summary>
    public AppSettings Settings { get; }

    /// <summary>Settings persistence.</summary>
    public SettingsStore Store { get; }

    /// <summary>Drive enumeration.</summary>
    public IDriveWatcher Drives { get; }

    /// <summary>Medium query engine; null when no engine is wired.</summary>
    public IMediaInfoProvider? MediaInfo { get; }

    /// <summary>Medium polling (2 s) and the drive gate shared with the burn; null without a medium engine.</summary>
    public DriveMonitor? Monitor { get; }

    /// <summary>REC orchestration; null disables REC.</summary>
    public BurnCoordinator? Burner { get; }

    /// <summary>Per-drive simulation flags.</summary>
    public DriveFlags? Flags { get; }

    /// <summary>Project file document.</summary>
    public ProjectSession? Session { get; }

    /// <summary>"Save tags to files" service.</summary>
    public TagSaveService? TagSaver { get; }

    /// <summary>Burn reports; null writes none.</summary>
    public BurnReportStore? Reports { get; }

    /// <summary>Path of the report of the last REC run (null when none was written).</summary>
    public string? LastReportPath { get; private set; }

    /// <summary>LCD panel.</summary>
    public LcdViewModel Lcd { get; }

    /// <summary>Action bar.</summary>
    public ActionBarViewModel ActionBar { get; }

    /// <summary>Play mode (design §5); null when no player is wired.</summary>
    public PlayerViewModel? Player { get; }

    /// <summary>Rip mode (CD rip design §5); null when no rip is wired.</summary>
    public RipViewModel? Rip { get; }

    /// <summary>Burn, Play or Rip (design §5.1); the app always starts in Burn.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayMode), nameof(IsBurnMode), nameof(IsRipMode), nameof(ShowAudioCdHint))]
    private AppMode mode = AppMode.Burn;

    /// <summary>Play mode is shown.</summary>
    public bool IsPlayMode => Mode == AppMode.Play;

    /// <summary>Burn mode is shown.</summary>
    public bool IsBurnMode => Mode == AppMode.Burn;

    /// <summary>Rip mode is shown.</summary>
    public bool IsRipMode => Mode == AppMode.Rip;

    /// <summary>A rip is running (CD rip design §6.5): the mode selector, REC and Eject are locked.</summary>
    public bool IsRipping => Rip?.IsRipping == true;

    /// <summary>A burn, erase, verify or rip holds the drive: Options (drive choice) is locked.</summary>
    public bool IsDriveInUse => IsBurning || IsRipping;

    /// <summary>
    /// The Burn/Play/Rip selector is enabled: not while a burn, erase, verify, rip or project operation runs.
    /// </summary>
    public bool CanSwitchMode => !IsBurning && !IsBusy && !IsRipping;

    /// <summary>
    /// Burn mode with a project and an audio CD in the drive: the LCD only says "Audio CD · press Play" (design §5.3).
    /// </summary>
    public bool ShowAudioCdHint => Mode == AppMode.Burn && Project.Tracks > 0 && Media?.ClosedAudio == true;

    /// <summary>Album header and track table; null only in tests that feed <see cref="Project"/> directly.</summary>
    public TrackListViewModel? Tracks { get; }

    /// <summary>Window title: <c>MusicBurner — project</c>, with <c>*</c> when there are unsaved changes.</summary>
    public string WindowTitle
    {
        get
        {
            var app = Localizer.Instance["AppTitle"];
            return Session is null ? app : $"{app} — {Session.DisplayName}{(Session.IsDirty ? " *" : "")}";
        }
    }

    /// <summary>A burn, erase or verification is running.</summary>
    public bool IsBurning => ActionBar.IsBurning;

    /// <summary>Project figures shown by the LCD (from <see cref="Tracks"/> when present).</summary>
    [ObservableProperty]
    private ProjectSummary project = ProjectSummary.Empty;

    /// <summary>Selected recorder, or null without drives.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveStatus))]
    private DriveId? currentDrive;

    /// <summary>Loaded medium, or null (no disc or unreadable). May lag behind the drive: REC reads it again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveStatus), nameof(ShowAudioCdHint))]
    private MediaInfo? media;

    /// <summary>Bottom bar drive status, e.g. <c>F: GU90N · ready</c> ("ready" only for a usable blank disc).</summary>
    public string DriveStatus
    {
        get
        {
            var loc = Localizer.Instance;
            if (CurrentDrive is null) return loc["DriveStatusNoDrive"];
            var state = Media is null || Media.Kind == MediaKind.None ? loc["DriveStatusNoDisc"]
                : LcdViewModel.IsUsableBlank(Media) ? loc["DriveStatusReady"]
                : loc["DriveStatusNotWritable"];
            return $"{DriveLabel.Short(CurrentDrive.DisplayName)} · {state}";
        }
    }

    partial void OnProjectChanged(ProjectSummary value)
    {
        OnPropertyChanged(nameof(ShowAudioCdHint));
        RefreshLcd();
    }

    partial void OnModeChanged(AppMode value)
    {
        Lcd.AudioCdHint = ShowAudioCdHint;
        Lcd.IsPlayFace = value == AppMode.Play;
        Lcd.IsRipFace = value == AppMode.Rip;
    }

    /// <summary>Drive the player was loaded from (Play mode); a different selected drive reloads the player.</summary>
    private DriveId? _playerDrive;

    /// <summary>The player holds the drive: entered and not left yet (only touched by the player sync chain).</summary>
    private bool _playerEntered;

    /// <summary>Drive the rip was entered on (Rip mode); a different selected drive enters the rip again.</summary>
    private DriveId? _ripDrive;

    /// <summary>The rip is entered (only touched by the sync chain).</summary>
    private bool _ripEntered;

    /// <summary>
    /// The rip's latest disc read and lookup (enter or medium change), observed for errors only. Not awaited by the
    /// chain: the MusicBrainz lookup (seconds when offline) and its release picker must not hold up a mode switch.
    /// Leaving cancels it and waits for the rip's drive reads instead (<see cref="RipViewModel.WhenDriveIdleAsync"/>).
    /// </summary>
    private Task _ripLoad = Task.CompletedTask;

    /// <summary>
    /// Player and rip operations (enter, leave, reload) run one after the other in this chain, each bringing the player
    /// and the rip in line with <see cref="Mode"/> as it is when the operation runs; the mode being left is always left
    /// before the other is entered. A burn waits for the whole chain (<see cref="RecCoreAsync"/>): the player must have
    /// released the drive before the burner takes it.
    /// </summary>
    private Task _playerSync = Task.CompletedTask;

    /// <summary>Previous snapshot delivered by the monitor (stale ones included): a disc insert is a change from it.</summary>
    private MediaSnapshot? _previousSnapshot;

    /// <summary>
    /// Switches between Burn, Play and Rip (design §5.3, CD rip design §5.2). Entering Play loads the disc of the selected
    /// drive; leaving it stops and unloads. Entering Rip leaves Play first, then reads the disc and looks it up; leaving
    /// it abandons the read. The Burn project is never touched. Does nothing while <see cref="CanSwitchMode"/> is false.
    /// </summary>
    public async Task SetModeAsync(AppMode mode)
    {
        if (mode == Mode || !CanSwitchMode)
        {
            // A selector toggle clicked without effect has flipped itself: make it read the state again.
            OnPropertyChanged(nameof(IsPlayMode));
            OnPropertyChanged(nameof(IsBurnMode));
            OnPropertyChanged(nameof(IsRipMode));
            return;
        }

        Mode = mode;
        await SyncPlayerAsync(mediumChanged: false).ConfigureAwait(true);
    }

    /// <summary>Selector button: <see cref="SetModeAsync"/>.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectMode(AppMode mode) => SetModeAsync(mode);

    /// <summary>
    /// "Listen now?" after a burn (design §5.3): only for a finished burn (not a simulation) whose every verification
    /// passed (or that was not verified), when "eject when done" is off. With several copies REC ends once, after the
    /// last copy.
    /// </summary>
    public bool ShouldOfferListenNow(BurnOutcome o)
    {
        ArgumentNullException.ThrowIfNull(o);
        return o.Result == BurnResult.Success && !Settings.EjectWhenDone && !Settings.TestWrite && o.Reports.All(r => r.Ok);
    }

    /// <summary>"Yes" to "Listen now?": switches to Play and starts track 1.</summary>
    public async Task ListenNowAsync()
    {
        await SetModeAsync(AppMode.Play).ConfigureAwait(true);
        if (Mode == AppMode.Play) Player?.PlayTrack(1);
    }

    /// <summary>
    /// Keyboard shortcuts of Play mode (design §5.2): Space plays/pauses, Ctrl+Left / Ctrl+Right go to the previous /
    /// next track. Null (not handled) in Burn mode, while a text box has the focus, or for any other key.
    /// </summary>
    public ICommand? PlayShortcut(Key key, KeyModifiers modifiers, bool textInputFocused)
    {
        if (Mode != AppMode.Play || Player is not { } player || textInputFocused) return null;
        return (key, modifiers) switch
        {
            (Key.Space, KeyModifiers.None) => player.PlayPauseCommand,
            (Key.Left, KeyModifiers.Control) => player.PreviousCommand,
            (Key.Right, KeyModifiers.Control) => player.NextCommand,
            _ => null,
        };
    }

    /// <summary>
    /// The recorder the player uses: the monitor's selection (settings choice, else the first drive); without a monitor,
    /// the drive the window shows.
    /// </summary>
    private DriveId? SelectedDrive() => Monitor is { } monitor ? monitor.Source.Select(Settings) : CurrentDrive;

    /// <summary>
    /// Queues a player sync after the operations already queued, so overlapping switches never interleave. Completes
    /// when the player is in line with <see cref="Mode"/> as it was when this sync ran.
    /// </summary>
    private Task SyncPlayerAsync(bool mediumChanged)
    {
        if (Player is null && Rip is null) return Task.CompletedTask;
        var next = SyncAfterAsync(_playerSync, mediumChanged);
        _playerSync = next;
        return next;
    }

    private async Task SyncAfterAsync(Task previous, bool mediumChanged)
    {
        await previous.ConfigureAwait(true); // never faults: each sync catches its own errors
        try
        {
            // One mode for every step: a switch made while this sync awaits queues its own sync, which then leaves
            // this mode before entering the next one. Re-reading Mode here could enter the rip while the player that
            // this sync just entered still holds the drive.
            var mode = Mode;

            // The mode being left is left first: the rip outside Rip mode, then the player (which also enters Play).
            if (Rip is { } leaving && mode != AppMode.Rip) await LeaveRipAsync(leaving).ConfigureAwait(true);
            if (Player is { } player) await SyncPlayerCoreAsync(player, mode, mediumChanged).ConfigureAwait(true);
            if (Rip is { } rip && mode == AppMode.Rip) await SyncRipCoreAsync(rip, mediumChanged).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Player sync failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Rip mode: enters the rip (the player was left just before); another selected drive enters it again; the same
    /// drive reads the disc again when the medium changed (the rip ignores it while ripping).
    /// </summary>
    private async Task SyncRipCoreAsync(RipViewModel rip, bool mediumChanged)
    {
        var drive = SelectedDrive();
        if (_ripEntered && drive != _ripDrive) await LeaveRipAsync(rip).ConfigureAwait(true);

        if (!_ripEntered)
        {
            _ripDrive = drive;
            _ripEntered = true;
            _ripLoad = ObserveRipLoad(rip.EnterAsync());
        }
        else if (mediumChanged)
        {
            _ripLoad = ObserveRipLoad(rip.OnMediaChangedAsync()); // supersedes (and abandons) the read before it
        }
    }

    /// <summary>
    /// Leaves the rip (a running rip is stopped and awaited) and waits until it no longer uses the drive: its TOC
    /// reads, superseded ones included, and its CD-Text read. Only then may the player or the burner take the drive.
    /// </summary>
    private async Task LeaveRipAsync(RipViewModel rip)
    {
        if (!_ripEntered) return;
        _ripEntered = false;
        await rip.LeaveAsync().ConfigureAwait(true);
        await rip.WhenDriveIdleAsync().ConfigureAwait(true);
    }

    /// <summary>A rip read that never faults (later syncs await it).</summary>
    private static async Task ObserveRipLoad(Task load)
    {
        try
        {
            await load.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Rip load failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Burn or Rip mode: leaves the player (stop, unload, drive released). Play mode: enters it; another selected drive
    /// reloads it from scratch (the player keeps its transport open between loads, so the old drive is unloaded
    /// first); the same drive only reloads the disc when the medium changed.
    /// </summary>
    private async Task SyncPlayerCoreAsync(PlayerViewModel player, AppMode mode, bool mediumChanged)
    {
        if (mode != AppMode.Play)
        {
            if (!_playerEntered) return;
            _playerEntered = false;
            await player.LeaveAsync().ConfigureAwait(true);
            return;
        }

        var drive = SelectedDrive();
        if (_playerEntered && drive != _playerDrive)
        {
            _playerEntered = false;
            await player.LeaveAsync().ConfigureAwait(true);
        }

        if (!_playerEntered)
        {
            _playerDrive = drive;
            _playerEntered = true;
            await player.EnterAsync().ConfigureAwait(true);
        }
        else if (mediumChanged)
        {
            await player.OnMediaChangedAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Creates the Options model over the shared settings; changes apply to this window as they happen.</summary>
    public OptionsViewModel CreateOptions()
    {
        var options = new OptionsViewModel(Settings, Store, Drives, Flags);
        options.SettingsChanged += (_, _) => ApplySettings();
        return options;
    }

    /// <summary>
    /// Re-reads settings that affect the window: drive choice (re-reads the medium), default speed
    /// (re-selects the dropdown default, forgetting a manual pick) and estimate inputs.
    /// </summary>
    public void ApplySettings()
    {
        // Copies are edited both here (LCD field) and in Options/project files: the settings value wins.
        Lcd.Copies = Settings.Copies;
        var speedChanged = Settings.SpeedX != _appliedSpeedX;
        _appliedSpeedX = Settings.SpeedX;
        // Charset, CD-Text language and initial silence affect cell warnings and the LCD figures.
        Tracks?.RefreshAll();
        if (Player is not null)
        {
            // Intro scan / Across changes durations, and a drive chosen in Options while in Play mode.
            Player.ApplyOptions();
            if (Mode == AppMode.Play) _ = SyncPlayerAsync(mediumChanged: false);
        }

        // Folder, format and quality changed in Options reach the Rip bar; a drive chosen in Options while in Rip mode:
        // the rip reads that drive.
        Rip?.ApplyOptions();
        if (Mode == AppMode.Rip) _ = SyncPlayerAsync(mediumChanged: false);

        if (CurrentDrive?.Id != Settings.DriveId && Drives.Drives.Any(d => d.Id == Settings.DriveId))
        {
            _ = RefreshMediaAsync(resetSpeed: speedChanged);
            return;
        }

        if (speedChanged) ActionBar.SetDriveSpeeds(Media?.WriteSpeedsX ?? [], resetChoice: true);
        RefreshLcd();
    }

    /// <summary>
    /// Re-selects the drive (settings choice or first) and re-reads the medium on a worker thread; the result
    /// is applied on the calling (UI) context. Only the latest refresh is applied.
    /// </summary>
    public async Task RefreshMediaAsync(bool resetSpeed = false)
    {
        var generation = ++_refreshGeneration;
        MediaSnapshot snap;
        if (Monitor is null)
        {
            var list = Drives.Drives;
            snap = new MediaSnapshot(list.FirstOrDefault(d => d.Id == Settings.DriveId) ?? list.FirstOrDefault(), null);
        }
        else
        {
            snap = await Monitor.QueryAsync().ConfigureAwait(true);
        }

        // Only the latest refresh is applied; a newer snapshot of the monitor wins over this one.
        if (generation != _refreshGeneration || (Monitor is not null && !ReferenceEquals(snap, Monitor.Last))) return;
        Apply(snap, resetSpeed);
    }

    private void OnMonitorChanged(MediaSnapshot snap)
    {
        // Events arrive in publication order; every one counts as the "previous" reading of the next.
        var previous = _previousSnapshot;
        _previousSnapshot = snap;

        // While REC runs the drive belongs to the burn; the window re-reads the medium when it ends.
        // Events are delivered through the UI queue: an older snapshot that arrives late is dropped.
        if (IsBurning || !ReferenceEquals(snap, Monitor?.Last)) return;
        Apply(snap, resetSpeed: false);
        if (Mode is AppMode.Play or AppMode.Rip)
        {
            _ = SyncPlayerAsync(mediumChanged: true);
        }
        else if (IsAudioCdInserted(previous, snap) && Project.Tracks == 0 && Player is not null && CanSwitchMode)
        {
            // An audio CD inserted with an empty project: play it (with a project the LCD only shows the hint,
            // design §5.3).
            _ = SetModeAsync(AppMode.Play);
        }
    }

    /// <summary>
    /// A real insert: the same drive read before without an audio CD, now with one. The first reading (app start, an
    /// audio CD already in the drive) and a change of drive are not inserts: the app stays in Burn.
    /// </summary>
    private static bool IsAudioCdInserted(MediaSnapshot? previous, MediaSnapshot snap) =>
        previous is not null && snap.Drive is not null && previous.Drive == snap.Drive
        && previous.Media?.ClosedAudio != true && snap.Media?.ClosedAudio == true;

    private void Apply(MediaSnapshot snap, bool resetSpeed)
    {
        CurrentDrive = snap.Drive;
        Media = snap.Media;
        ActionBar.HasDrive = snap.Drive is not null;
        ActionBar.SetDriveSpeeds(snap.Media?.WriteSpeedsX ?? [], resetSpeed);
        RefreshLcd();
    }

    /// <summary>Pushes drive, medium, project and estimate into the LCD and REC availability into the bar.</summary>
    public void RefreshLcd()
    {
        Lcd.DriveName = CurrentDrive is null ? null : DriveLabel.Short(CurrentDrive.DisplayName);
        Lcd.Album = Project.Album;
        Lcd.Artist = Project.Artist;
        Lcd.SpeedX = ActionBar.SelectedSpeedX;
        var silence = Settings.InitialSilenceSectors / LcdViewModel.SectorsPerSecond;
        // Max read speed: a CD recorder reads at least as fast as its fastest write speed for the disc.
        var readX = Media?.WriteSpeedsX.Count > 0 ? Media.WriteSpeedsX.Max() : BurnEstimate.VerifyReadSpeedX;
        var estimate = Media is null ? TimeSpan.Zero : BurnEstimate.Compute(Project.UsedSectors, Lcd.SpeedX, Settings.Verify, readX,
            Settings.VerifyMode == VerifyMode.Quick ? BurnEstimate.QuickVerifyFraction : 1.0);
        Lcd.Update(Media, Project.UsedSectors, Project.CdTextPercent, Project.Tracks, silence, estimate);
        Lcd.AudioCdHint = ShowAudioCdHint;
        ActionBar.CanRecord = Lcd.CanRecord && Project.Tracks > 0 && Project.MissingTracks == 0;
    }

    /// <summary>
    /// REC: runs the <see cref="Burner"/> on the project with the selected speed. The LCD follows the run;
    /// <paramref name="showOutcome"/> (result dialog) is awaited before the LCD leaves the operation state
    /// (<see cref="LcdViewModel.EndOperation"/>), on success, failure and cancel alike. Returns null if REC is not possible
    /// (no burner, already burning, or a project/file operation is running: <see cref="IsBusy"/>).
    /// </summary>
    public Task<BurnOutcome?> RecAsync(IBurnPrompts? prompts, Func<BurnOutcome, Task>? showOutcome = null)
    {
        // Only in Burn mode: never from Play or Rip, ripping or not (CD rip design §6.5).
        if (Burner is null || Tracks is null || IsBurning || IsBusy || Mode != AppMode.Burn || IsRipping)
        {
            return Task.FromResult<BurnOutcome?>(null);
        }

        var run = RecCoreAsync(Burner, Tracks, prompts, showOutcome);
        CurrentRec = run;
        return run;
    }

    /// <summary>The REC run in progress or last run, including its result dialog (closing waits for it).</summary>
    public Task? CurrentRec { get; private set; }

    private async Task<BurnOutcome?> RecCoreAsync(BurnCoordinator burner, TrackListViewModel tracks, IBurnPrompts? prompts,
                                                  Func<BurnOutcome, Task>? showOutcome)
    {
        ActionBar.IsBurning = true;
        OnPropertyChanged(nameof(IsBurning));
        OnPropertyChanged(nameof(CanSwitchMode));
        using var cts = new CancellationTokenSource();
        _burnCts = cts;
        BurnOutcome outcome;
        // Taken before the run: the report describes the settings and drive the run started with.
        var reportInfo = Reports is null ? null : ReportInfo(tracks);
        try
        {
            // A mode switch may still be releasing the drive (player stopping, read speed restored, transport closed):
            // nothing of the burn may reach the drive before it is done.
            await _playerSync.ConfigureAwait(true);
            var ui = new UiProgress<LcdUpdate>(this, u => u.ApplyTo(Lcd));
            outcome = await burner.RunAsync(tracks.Project, Settings, ui, cts.Token, prompts, ActionBar.SelectedSpeedX)
                                  .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = new BurnOutcome(BurnResult.Failed, "Unexpected", ex.Message);
        }
        finally
        {
            _burnCts = null;
            ActionBar.IsBurning = false;
            OnPropertyChanged(nameof(IsBurning));
            OnPropertyChanged(nameof(CanSwitchMode));
        }

        LastReportPath = null;
        if (Reports is not null && reportInfo is not null)
        {
            try
            {
                // A report must never break a burn: the store traces its IO errors.
                LastReportPath = Reports.Write(outcome, reportInfo);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning($"Burn report failed: {ex.Message}");
            }
        }

        try
        {
            if (outcome.Code == "MissingFiles") foreach (var r in tracks.Rows) r.NotifySourceChanged();
            if (showOutcome is not null) await showOutcome(outcome).ConfigureAwait(true);
        }
        finally
        {
            Lcd.EndOperation();
            tracks.RefreshAll();
            _ = RefreshMediaAsync();
        }

        return outcome;
    }

    /// <summary>Project, drive and settings of the burn report of a run starting now.</summary>
    private BurnReportInfo ReportInfo(TrackListViewModel tracks)
    {
        var disc = tracks.Project.Disc.Values;
        return BurnReportInfo.From(Settings, ActionBar.SelectedSpeedX) with
        {
            ProjectPath = Session?.FilePath,
            AlbumTitle = disc.TryGetValue(CdTextField.Title, out var title) ? title : null,
            AlbumPerformer = disc.TryGetValue(CdTextField.Performer, out var performer) ? performer : null,
            DriveName = CurrentDrive?.DisplayName,
        };
    }

    /// <summary>
    /// Resource key of the stop confirmation: while verifying, the disc is already written and stopping only skips the
    /// check; otherwise a CD-R being written becomes unusable.
    /// </summary>
    public string CancelConfirmTextKey => Lcd.IsVerifying ? "CancelConfirmTextVerify" : "CancelConfirmText";

    /// <summary>Resource key of the confirmation shown when the window is closed during a run (phase-aware too).</summary>
    public string CloseBurningTextKey => Lcd.IsVerifying ? "CloseVerifyingText" : "CloseBurningText";

    /// <summary>Resource key of the confirmation shown when the window is closed during a rip.</summary>
    public string CloseRippingTextKey => "CloseRippingText";

    /// <summary>
    /// Resource key of the question to ask before the window closes: a running burn (<see cref="CloseBurningTextKey"/>)
    /// or rip (<see cref="CloseRippingTextKey"/>); null when nothing runs.
    /// </summary>
    public string? CloseConfirmTextKey => IsBurning ? CloseBurningTextKey : IsRipping ? CloseRippingTextKey : null;

    /// <summary>Cancels a running REC (the view asks first, see <see cref="CancelConfirmTextKey"/>).</summary>
    public void CancelBurn() => _burnCts?.Cancel();

    /// <summary>
    /// Stops a running rip and waits until it has ended (the track in progress is discarded, the log written): "Yes" to
    /// closing the window while ripping. Never throws.
    /// </summary>
    public async Task StopRipAsync()
    {
        if (Rip is not { } rip) return;
        if (rip.StopCommand.CanExecute(null)) rip.StopCommand.Execute(null);
        if (rip.RipCommand.ExecutionTask is not { } run) return;
        try
        {
            await run.ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Rip ended with an error while closing: {ex.Message}");
        }
    }

    private int _busyOps;

    /// <summary>
    /// A project/file operation runs (Open, New, Save tags, Locate, import): REC, eject and add are disabled and
    /// <see cref="RecAsync"/> does nothing until it ends.
    /// </summary>
    public bool IsBusy => _busyOps > 0 || Tracks?.IsImporting == true || Tracks?.IsRelinking == true;

    /// <summary>Runs <paramref name="operation"/> as a busy operation: table locked, REC and eject gated for its whole length.</summary>
    /// <returns>False (nothing done) when a burn or another busy operation runs.</returns>
    public async Task<bool> RunBusyAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (IsBurning || IsBusy) return false;
        _busyOps++;
        UpdateBusy();
        try
        {
            await operation().ConfigureAwait(true);
            return true;
        }
        finally
        {
            _busyOps--;
            UpdateBusy();
            if (_busyOps == 0 && _opsDone is { } done)
            {
                _opsDone = null;
                done.TrySetResult();
            }
        }
    }

    private TaskCompletionSource? _opsDone;

    /// <summary>
    /// Completes when no <see cref="RunBusyAsync"/> operation runs. Closing waits for it: "Save tags" rewrites the
    /// audio files in place, and ending the process in the middle can leave one truncated.
    /// </summary>
    public Task WhenFileOperationsDoneAsync()
    {
        if (_busyOps == 0) return Task.CompletedTask;
        return (_opsDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    /// <summary>A <see cref="RunBusyAsync"/> operation runs (Open, New, Save tags...).</summary>
    public bool HasFileOperation => _busyOps > 0;

    private void UpdateBusy()
    {
        ActionBar.IsBusy = IsBusy;
        if (Tracks is not null) Tracks.IsLocked = ActionBar.IsBurning || _busyOps > 0;
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanSwitchMode));
    }

    /// <summary>
    /// Opens a project file and applies its burn options (a busy operation). Throws
    /// <see cref="Core.Project.ProjectNetworkPathsException"/> when it refers to other computers and
    /// <paramref name="allowNetworkPaths"/> is false.
    /// </summary>
    public Task<bool> OpenProjectAsync(string path, bool allowNetworkPaths = false) =>
        Session is null ? Task.FromResult(false) : RunBusyAsync(async () =>
        {
            await Session.OpenAsync(path, allowNetworkPaths).ConfigureAwait(true);
            ApplySettings();
            Session.MarkClean();
        });

    /// <summary>Starts a new empty project (a busy operation).</summary>
    public Task<bool> NewProjectAsync() =>
        Session is null ? Task.FromResult(false) : RunBusyAsync(() =>
        {
            Session.New();
            ApplySettings();
            Session.MarkClean();
            return Task.CompletedTask;
        });

    /// <summary>"Save tags to files" on a worker thread (a busy operation); null when it could not start.</summary>
    public async Task<TagSaveResult?> SaveTagsAsync()
    {
        if (TagSaver is not { } saver || Tracks is not { } tracks) return null;
        TagSaveResult? result = null;
        await RunBusyAsync(async () => result = await Task.Run(() => saver.SaveAll(tracks.Project)).ConfigureAwait(true))
            .ConfigureAwait(true);
        return result;
    }

    private void OnLcdChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The LCD copies field edits the persisted setting shared with the Options window.
        if (e.PropertyName != nameof(LcdViewModel.Copies) || Settings.Copies == Lcd.Copies) return;
        Settings.Copies = Lcd.Copies;
        Store.Save(Settings);
    }

    private void OnActionBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActionBarViewModel.IsBurning))
        {
            Lcd.IsOperationActive = ActionBar.IsBurning;
            OnPropertyChanged(nameof(CanSwitchMode));
            OnPropertyChanged(nameof(IsDriveInUse));
        }

        if (e.PropertyName == nameof(ActionBarViewModel.SelectedSpeedX)) RefreshLcd();
        else if (e.PropertyName == nameof(ActionBarViewModel.EjectWhenDone)) Store.Save(Settings);
        else if (Tracks is not null && e.PropertyName == nameof(ActionBarViewModel.ExtraVisible)) Tracks.ExtraVisible = ActionBar.ExtraVisible;
        else if (Tracks is not null && e.PropertyName == nameof(ActionBarViewModel.IsBurning)) Tracks.IsLocked = ActionBar.IsBurning || _busyOps > 0;
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => a(), null);
    }

    /// <summary>Progress delivered on the window's context (directly when there is none, as in tests).</summary>
    private sealed class UiProgress<T>(MainWindowViewModel owner, Action<T> action) : IProgress<T>
    {
        public void Report(T value) => owner.OnUi(() => action(value));
    }
}
