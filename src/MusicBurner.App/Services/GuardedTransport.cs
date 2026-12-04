using MusicBurner.Optical;

namespace MusicBurner.App.Services;

/// <summary>
/// Transport decorator used for a burn. It tells "the disc was written but the tray could not be unlocked" apart from a
/// real failure: once SYNCHRONIZE CACHE succeeded after the writes, a failing PREVENT ALLOW MEDIUM REMOVAL (or a failing
/// release of exclusive access) only deserves a warning. ReleaseExclusive failures are recorded and swallowed, so they
/// never mask the original error of a failed burn either.
/// </summary>
public sealed class GuardedTransport(IMmcTransport inner) : IMmcTransport
{
    private const byte Write10 = 0x2A;
    private const byte SynchronizeCache = 0x35;
    private const byte PreventAllow = 0x1E;

    /// <inheritdoc />
    public int MaxTransferBytes => inner.MaxTransferBytes;

    /// <summary>A WRITE(10) was sent.</summary>
    public bool WriteStarted { get; private set; }

    /// <summary>SYNCHRONIZE CACHE succeeded after the writes: the lead-out was written and the disc closed.</summary>
    public bool Closed { get; private set; }

    /// <summary>Opcode of the last command that failed (CHECK CONDITION or exception), or null.</summary>
    public byte? LastFailedOpcode { get; private set; }

    /// <summary>Last ReleaseExclusive failure, if any.</summary>
    public Exception? ReleaseFailure { get; private set; }

    /// <summary>True when a burn error came only from unlocking the tray after the disc was closed.</summary>
    public bool OnlyUnlockFailedAfterClose => Closed && LastFailedOpcode == PreventAllow;

    /// <inheritdoc />
    public void AcquireExclusive(string appName) => inner.AcquireExclusive(appName);

    /// <inheritdoc />
    public void ReleaseExclusive()
    {
        try
        {
            inner.ReleaseExclusive();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReleaseFailure = ex;
        }
    }

    /// <inheritdoc />
    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        var op = cdb.Length > 0 ? cdb[0] : (byte)0;
        MmcResult r;
        try
        {
            r = inner.Execute(cdb, dataIn, dataOut, timeout);
        }
        catch
        {
            LastFailedOpcode = op;
            _previousOk = false;
            throw;
        }

        if (!r.Ok)
        {
            LastFailedOpcode = op;
            _previousOk = false;
            return r;
        }

        // A SYNCHRONIZE CACHE right after a failed command is the burner's abort flush, not the normal close.
        if (op == Write10) WriteStarted = true;
        else if (op == SynchronizeCache && WriteStarted && _previousOk) Closed = true;
        _previousOk = true;
        return r;
    }

    private bool _previousOk = true;

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();
}
