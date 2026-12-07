namespace MusicBurner.App.ViewModels;

/// <summary>What the main window shows (design §5.1): the burn project, the disc player or the rip (CD rip design §5.1).</summary>
public enum AppMode
{
    /// <summary>Burn project: album header, editable track table and the REC action bar.</summary>
    Burn,

    /// <summary>CD player: the disc's tracks (read-only) and the transport controls.</summary>
    Play,

    /// <summary>CD rip: album header and track table with the names, format and folder, and the RIP action bar.</summary>
    Rip,
}
