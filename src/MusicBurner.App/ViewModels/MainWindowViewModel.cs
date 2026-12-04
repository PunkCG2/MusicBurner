using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.ViewModels;

/// <summary>Root view model of the single main window (spec §6.1).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    /// <summary>Creates the view model.</summary>
    public MainWindowViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives,
                               IMediaInfoProvider? mediaInfo = null)
    {
        Settings = settings;
        Store = store;
        Drives = drives;
        MediaInfo = mediaInfo;
    }

    /// <summary>Current settings (shared instance).</summary>
    public AppSettings Settings { get; }

    /// <summary>Settings persistence.</summary>
    public SettingsStore Store { get; }

    /// <summary>Drive enumeration.</summary>
    public IDriveWatcher Drives { get; }

    /// <summary>Medium query engine; null until the platform engine is wired.</summary>
    public IMediaInfoProvider? MediaInfo { get; }
}
