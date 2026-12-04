namespace MusicBurner.App;

/// <summary>Direct drive actions triggered from the action bar. Real: <see cref="Platform.MmcDriveCommands"/>; demo: <see cref="Fakes.FakeDriveCommands"/>.</summary>
public interface IDriveCommands
{
    /// <summary>Opens the tray of the selected recorder (START STOP UNIT, LoEj = 1).</summary>
    void Eject();
}
