using MusicBurner.Optical;

namespace MusicBurner.App.Platform;

/// <summary>
/// Placeholder used outside <c>--demo</c> until the real platform watcher (MusicBurner.Platform.Windows)
/// is wired in: reports no drives, so the UI shows the "no drive / NO DISC" state.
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
