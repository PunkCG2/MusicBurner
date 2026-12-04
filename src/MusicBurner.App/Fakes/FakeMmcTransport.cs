using MusicBurner.Optical;

namespace MusicBurner.App.Fakes;

/// <summary>Demo transport: accepts every command and transfers nothing.</summary>
public sealed class FakeMmcTransport : IMmcTransport
{
    /// <inheritdoc />
    public int MaxTransferBytes => 64 * 1024;

    /// <inheritdoc />
    public void AcquireExclusive(string appName) { }

    /// <inheritdoc />
    public void ReleaseExclusive() { }

    /// <inheritdoc />
    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout) =>
        new(true, default, 0);

    /// <inheritdoc />
    public void Dispose() { }
}
