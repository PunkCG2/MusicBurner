using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Platform;

/// <summary>
/// Action-bar drive commands over the MMC engine: eject sends START STOP UNIT (LoEj = 1) to the selected recorder on a
/// worker thread (the transport marshals it to its <c>DriveWorker</c>), so the UI never waits for the tray.
/// </summary>
public sealed class MmcDriveCommands(DriveMediaSource media, AppSettings settings, IDiscHandling handling) : IDriveCommands
{
    /// <inheritdoc />
    public Task EjectAsync()
    {
        var drive = media.Select(settings);
        if (drive is null) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                using var t = media.Drives.Open(drive);
                handling.Eject(t);
            }
            catch (OpticalException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Eject of {drive.DisplayName} failed: {ex.Message}");
                throw;
            }
        });
    }
}
