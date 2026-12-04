using MusicBurner.Optical;

namespace MusicBurner.App.Platform;

/// <summary>
/// Fallback when no platform watcher can be created (not Windows, or IMAPI2 unavailable): reports no drives, so the UI
/// shows the "no drive / NO DISC" state and the project can still be edited.
/// </summary>
public sealed class NoDriveWatcher : IDriveWatcher
{
    /// <inheritdoc />
    public IReadOnlyList<DriveId> Drives => [];

    /// <inheritdoc />
    public event EventHandler? DrivesChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public IMmcTransport Open(DriveId id) => throw new OpticalException($"Drive not available: {id.DisplayName}");
}
