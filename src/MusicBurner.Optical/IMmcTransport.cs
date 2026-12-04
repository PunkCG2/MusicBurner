namespace MusicBurner.Optical;

/// <summary>Platform transport for raw MMC commands to one optical drive (spec §5.1).</summary>
public interface IMmcTransport : IDisposable
{
    /// <summary>Largest data transfer the drive/transport accepts per command, in bytes.</summary>
    int MaxTransferBytes { get; }

    /// <summary>Takes exclusive access to the drive (Windows: AcquireExclusiveAccess; Linux: O_EXCL).</summary>
    void AcquireExclusive(string appName);

    /// <summary>Releases exclusive access.</summary>
    void ReleaseExclusive();

    /// <summary>Executes <paramref name="cdb"/>; at most one of <paramref name="dataIn"/>/<paramref name="dataOut"/> is non-empty.</summary>
    MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout);
}
