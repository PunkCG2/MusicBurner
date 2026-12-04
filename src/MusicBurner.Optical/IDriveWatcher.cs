namespace MusicBurner.Optical;

/// <summary>Opaque drive identifier plus a human-readable name.</summary>
public sealed record DriveId(string Id, string DisplayName);

/// <summary>Enumerates optical drives and notifies on arrival/removal.</summary>
public interface IDriveWatcher
{
    /// <summary>Currently present drives.</summary>
    IReadOnlyList<DriveId> Drives { get; }

    /// <summary>Raised when <see cref="Drives"/> changes.</summary>
    event EventHandler? DrivesChanged;

    /// <summary>Opens a transport to the given drive.</summary>
    IMmcTransport Open(DriveId id);
}
