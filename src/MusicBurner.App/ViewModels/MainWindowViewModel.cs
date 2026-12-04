using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.ViewModels;

/// <summary>Root view model of the single main window (spec §6.1).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    /// <summary>Creates the view model and reads the current drive and medium.</summary>
    public MainWindowViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives, LcdViewModel lcd,
                               ProjectSummary project, IMediaInfoProvider? mediaInfo = null)
    {
        Settings = settings;
        Store = store;
        Drives = drives;
        Lcd = lcd;
        Project = project;
        MediaInfo = mediaInfo;
        Drives.DrivesChanged += (_, _) => OnUi(RefreshMedia);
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

    /// <summary>Project figures shown by the LCD.</summary>
    [ObservableProperty]
    private ProjectSummary project = ProjectSummary.Empty;

    /// <summary>Selected recorder, or null without drives.</summary>
    [ObservableProperty]
    private DriveId? currentDrive;

    /// <summary>Loaded medium, or null (no disc or unreadable).</summary>
    [ObservableProperty]
    private MediaInfo? media;

    partial void OnProjectChanged(ProjectSummary value) => RefreshLcd();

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

        RefreshLcd();
    }

    /// <summary>Pushes drive, medium, project and estimate into the LCD.</summary>
    public void RefreshLcd()
    {
        Lcd.DriveName = CurrentDrive?.DisplayName;
        Lcd.Album = Project.Album;
        Lcd.Artist = Project.Artist;
        var silence = Settings.InitialSilenceSectors / LcdViewModel.SectorsPerSecond;
        var estimate = Media is null ? TimeSpan.Zero : BurnEstimate.Compute(Project.UsedSectors, Lcd.SpeedX, Settings.Verify);
        Lcd.Update(Media, Project.UsedSectors, Project.CdTextPercent, Project.Tracks, silence, estimate);
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => a(), null);
    }
}
