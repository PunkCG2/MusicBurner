namespace MusicBurner.App;

/// <summary>Direct drive actions triggered from the action bar. The MMC-backed implementation is wired in a later task.</summary>
public interface IDriveCommands
{
    /// <summary>Opens the tray of the selected recorder (START STOP UNIT, LoEj = 1).</summary>
    void Eject();
}
