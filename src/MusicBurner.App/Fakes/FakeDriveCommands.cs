namespace MusicBurner.App.Fakes;

/// <summary>Demo drive commands: counts ejects instead of moving a tray.</summary>
public sealed class FakeDriveCommands : IDriveCommands
{
    /// <summary>Number of <see cref="EjectAsync"/> calls.</summary>
    public int EjectCount { get; private set; }

    /// <summary>When set, <see cref="EjectAsync"/> fails with it (tests).</summary>
    public Exception? Failure { get; set; }

    /// <inheritdoc />
    public Task EjectAsync()
    {
        EjectCount++;
        return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
    }
}
