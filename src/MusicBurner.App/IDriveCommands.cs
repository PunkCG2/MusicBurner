namespace MusicBurner.App;

/// <summary>Direct drive actions triggered from the action bar. Real: <see cref="Platform.MmcDriveCommands"/>; demo: <see cref="Fakes.FakeDriveCommands"/>.</summary>
public interface IDriveCommands
{
    /// <summary>
    /// Opens the tray of the selected recorder (START STOP UNIT, LoEj = 1) off the UI thread. Faults when the drive
    /// refused or could not be reached (the action bar tells the user).
    /// </summary>
    Task EjectAsync();
}
