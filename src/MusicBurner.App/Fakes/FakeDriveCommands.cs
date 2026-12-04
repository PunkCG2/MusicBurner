namespace MusicBurner.App.Fakes;

/// <summary>Demo drive commands: counts ejects instead of moving a tray.</summary>
public sealed class FakeDriveCommands : IDriveCommands
{
    /// <summary>Number of <see cref="Eject"/> calls.</summary>
    public int EjectCount { get; private set; }

    /// <inheritdoc />
    public void Eject() => EjectCount++;
}
