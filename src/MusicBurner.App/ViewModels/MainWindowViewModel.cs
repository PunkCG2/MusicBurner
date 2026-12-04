using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.ViewModels;

/// <summary>Root view model of the single main window (spec §6.1).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private int _refreshGeneration;
    private int _appliedSpeedX;

    /// <summary>Creates the view model and reads the current drive and medium.</summary>
    public MainWindowViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives, LcdViewModel lcd,
                               ActionBarViewModel actionBar, ProjectSummary project,
                               IMediaInfoProvider? mediaInfo = null, TrackListViewModel? tracks = null)
    {
        Settings = settings;
        Store = store;
        Drives = drives;
        Lcd = lcd;
        ActionBar = actionBar;
        Project = project;
        MediaInfo = mediaInfo;
        Tracks = tracks;
        _appliedSpeedX = settings.SpeedX;
        if (tracks is not null)
        {
            // The track table owns the project: its figures feed the LCD, and the Extra toggle and the
            // burn lock of the action bar apply to it.
            tracks.ExtraVisible = ActionBar.ExtraVisible;
            tracks.IsLocked = ActionBar.IsBurning;
            tracks.Changed += (_, _) => Project = tracks.Summary;
            Project = tracks.Summary;
        }

        Drives.DrivesChanged += (_, _) => OnUi(() => _ = RefreshMediaAsync());
        ActionBar.PropertyChanged += OnActionBarChanged;
        Localizer.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(DriveStatus));
        RefreshLcd();
        _ = RefreshMediaAsync();
    }

    /// <summary>Current settings (shared instance).</summary>
    public AppSettings Settings { get; }

    /// <summary>Settings persistence.</summary>
    public SettingsStore Store { get; }

    /// <summary>Drive enumeration.</summary>
    public IDriveWatcher Drives { get; }

    /// <summary>Medium query engine; null until the platform engine is wired.</summary>
    public IMediaInfoProvider? MediaInfo { get; }

    /// <summary>LCD panel.</summary>
    public LcdViewModel Lcd { get; }

    /// <summary>Action bar.</summary>
    public ActionBarViewModel ActionBar { get; }

    /// <summary>Album header and track table; null only in tests that feed <see cref="Project"/> directly.</summary>
    public TrackListViewModel? Tracks { get; }

    /// <summary>Project figures shown by the LCD (from <see cref="Tracks"/> when present).</summary>
    [ObservableProperty]
    private ProjectSummary project = ProjectSummary.Empty;

    /// <summary>Selected recorder, or null without drives.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveStatus))]
    private DriveId? currentDrive;

    /// <summary>Loaded medium, or null (no disc or unreadable).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveStatus))]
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
            return $"{CurrentDrive.DisplayName} · {state}";
        }
    }

    partial void OnProjectChanged(ProjectSummary value) => RefreshLcd();

    /// <summary>Creates the Options model over the shared settings; changes apply to this window as they happen.</summary>
    public OptionsViewModel CreateOptions()
    {
        var options = new OptionsViewModel(Settings, Store, Drives);
        options.SettingsChanged += (_, _) => ApplySettings();
        return options;
    }

    /// <summary>
    /// Re-reads settings that affect the window: drive choice (re-reads the medium), default speed
    /// (re-selects the dropdown default, forgetting a manual pick) and estimate inputs.
    /// </summary>
    public void ApplySettings()
    {
        var speedChanged = Settings.SpeedX != _appliedSpeedX;
        _appliedSpeedX = Settings.SpeedX;
        if (CurrentDrive?.Id != Settings.DriveId && Drives.Drives.Any(d => d.Id == Settings.DriveId))
        {
            _ = RefreshMediaAsync(resetSpeed: speedChanged);
            return;
        }

        if (speedChanged) ActionBar.SetDriveSpeeds(Media?.WriteSpeedsX ?? [], resetChoice: true);
        // Charset, CD-Text language and initial silence affect cell warnings and the LCD figures.
        if (Tracks is not null) Tracks.RefreshAll();
        RefreshLcd();
    }

    /// <summary>
    /// Re-selects the drive (settings choice or first) and re-reads the medium on a worker thread; the result
    /// is applied on the calling (UI) context. Only the latest refresh is applied.
    /// </summary>
    public async Task RefreshMediaAsync(bool resetSpeed = false)
    {
        var generation = ++_refreshGeneration;
        var list = Drives.Drives;
        var drive = list.FirstOrDefault(d => d.Id == Settings.DriveId) ?? list.FirstOrDefault();
        var provider = MediaInfo;
        var media = drive is null || provider is null
            ? null
            : await Task.Run(() => Query(drive, provider)).ConfigureAwait(true);
        if (generation != _refreshGeneration) return;

        CurrentDrive = drive;
        Media = media;
        ActionBar.HasDrive = drive is not null;
        ActionBar.SetDriveSpeeds(media?.WriteSpeedsX ?? [], resetSpeed);
        RefreshLcd();
    }

    private MediaInfo? Query(DriveId drive, IMediaInfoProvider provider)
    {
        try
        {
            using var t = Drives.Open(drive);
            return provider.Query(t);
        }
        catch (Exception)
        {
            // Any drive/transport failure means "no usable medium"; the UI must keep running.
            return null;
        }
    }

    /// <summary>Pushes drive, medium, project and estimate into the LCD and REC availability into the bar.</summary>
    public void RefreshLcd()
    {
        Lcd.DriveName = CurrentDrive?.DisplayName;
        Lcd.Album = Project.Album;
        Lcd.Artist = Project.Artist;
        Lcd.SpeedX = ActionBar.SelectedSpeedX;
        var silence = Settings.InitialSilenceSectors / LcdViewModel.SectorsPerSecond;
        var estimate = Media is null ? TimeSpan.Zero : BurnEstimate.Compute(Project.UsedSectors, Lcd.SpeedX, Settings.Verify);
        Lcd.Update(Media, Project.UsedSectors, Project.CdTextPercent, Project.Tracks, silence, estimate);
        ActionBar.CanRecord = Lcd.CanRecord && Project.Tracks > 0;
    }

    private void OnActionBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActionBarViewModel.SelectedSpeedX)) RefreshLcd();
        else if (Tracks is not null && e.PropertyName == nameof(ActionBarViewModel.ExtraVisible)) Tracks.ExtraVisible = ActionBar.ExtraVisible;
        else if (Tracks is not null && e.PropertyName == nameof(ActionBarViewModel.IsBurning)) Tracks.IsLocked = ActionBar.IsBurning;
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => a(), null);
    }
}
