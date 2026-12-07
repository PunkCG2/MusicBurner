namespace MusicBurner.App.ViewModels;

/// <summary>What the main window shows (design §5.1): the burn project or the disc player.</summary>
public enum AppMode
{
    /// <summary>Burn project: album header, editable track table and the REC action bar.</summary>
    Burn,

    /// <summary>CD player: the disc's tracks (read-only) and the transport controls.</summary>
    Play,
}
