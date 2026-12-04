using MusicBurner.Optical;

namespace MusicBurner.App.Fakes;

/// <summary>Demo drive list (<c>--demo</c>): the author's reference recorder by default.</summary>
public sealed class FakeDriveWatcher : IDriveWatcher
{
    private List<DriveId> _drives;

    /// <summary>Creates the watcher with <paramref name="drives"/>, or one "F: GU90N" drive.</summary>
    public FakeDriveWatcher(params DriveId[] drives) =>
        _drives = drives.Length > 0 ? [.. drives] : [new DriveId("demo-f", "F: GU90N")];

    /// <inheritdoc />
    public IReadOnlyList<DriveId> Drives => _drives;

    /// <inheritdoc />
    public event EventHandler? DrivesChanged;

    /// <summary>Replaces the drive list and raises <see cref="DrivesChanged"/>.</summary>
    public void SetDrives(params DriveId[] drives)
    {
        _drives = [.. drives];
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public IMmcTransport Open(DriveId id) => new FakeMmcTransport();
}
