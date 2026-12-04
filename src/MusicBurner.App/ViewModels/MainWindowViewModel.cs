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

    /// <summary>Creates the view model and reads the current drive and medium.</summary>
    public MainWindowViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives, LcdViewModel lcd,
                               ActionBarViewModel actionBar, ProjectSummary project,
                               IMediaInfoProvider? mediaInfo = null)
    {
        Settings = settings;
        Store = store;
        Drives = drives;
        Lcd = lcd;
        ActionBar = actionBar;
        Project = project;
        MediaInfo = mediaInfo;
        Drives.DrivesChanged += (_, _) => OnUi(RefreshMedia);
        ActionBar.PropertyChanged += OnActionBarChanged;
        Localizer.Instance.LanguageChanged += (_, _) => OnPropertyChanged(nameof(DriveStatus));
        RefreshMedia();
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

    /// <summary>Project figures shown by the LCD.</summary>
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

    /// <summary>Bottom bar drive status, e.g. <c>F: GU90N · ready</c>.</summary>
    public string DriveStatus
    {
        get
        {
            var loc = Localizer.Instance;
            if (CurrentDrive is null) return loc["DriveStatusNoDrive"];
            var state = Media is null || Media.Kind == MediaKind.None ? loc["DriveStatusNoDisc"] : loc["DriveStatusReady"];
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

    /// <summary>Re-reads settings that affect the window (drive choice, speed default, estimate inputs).</summary>
    public void ApplySettings()
    {
        if (CurrentDrive?.Id != Settings.DriveId && Drives.Drives.Any(d => d.Id == Settings.DriveId))
            RefreshMedia();
        else
            RefreshLcd();
    }

    /// <summary>Re-selects the drive (settings choice or first) and re-reads the medium.</summary>
    public void RefreshMedia()
    {
        var list = Drives.Drives;
        CurrentDrive = list.FirstOrDefault(d => d.Id == Settings.DriveId) ?? list.FirstOrDefault();
        Media = null;
        if (CurrentDrive is not null && MediaInfo is not null)
        {
            try
            {
                using var t = Drives.Open(CurrentDrive);
                Media = MediaInfo.Query(t);
            }
            catch (OpticalException)
            {
                Media = null;
            }
        }

        ActionBar.HasDrive = CurrentDrive is not null;
        ActionBar.SetDriveSpeeds(Media?.WriteSpeedsX ?? []);
        RefreshLcd();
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
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => a(), null);
    }
}
