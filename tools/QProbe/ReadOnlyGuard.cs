using MusicBurner.Optical;

namespace QProbe;

/// <summary>
/// Transport wrapper for the read benchmark: only lets through commands that cannot write, blank, eject or change
/// write parameters. Anything else throws <see cref="InvalidOperationException"/> before reaching the drive. Never
/// takes exclusive access and does not own (dispose) the inner transport.
/// </summary>
/// <remarks>
/// Allowed: TEST UNIT READY (00h), REQUEST SENSE (03h), INQUIRY (12h), READ TOC (43h), GET CONFIGURATION (46h),
/// READ DISC INFORMATION (51h), MODE SENSE(10) (5Ah), GET PERFORMANCE (ACh), SET STREAMING (B6h, type 00h performance
/// descriptor only), READ CD MSF (B9h), SET CD SPEED (BBh), READ CD (BEh). The only data-out command is SET STREAMING
/// with a 28-byte performance descriptor (a speed request, not a write). MODE SELECT, WRITE, BLANK, START STOP UNIT,
/// SEND CUE SHEET, SYNCHRONIZE CACHE, CLOSE TRACK/SESSION, SEND OPC and every other opcode are refused.
/// </remarks>
public sealed class ReadOnlyGuard(IMmcTransport inner) : IMmcTransport
{
    private static readonly HashSet<byte> Allowed = [0x00, 0x03, 0x12, 0x43, 0x46, 0x51, 0x5A, 0xAC, 0xB6, 0xB9, 0xBB, 0xBE];

    /// <inheritdoc />
    public int MaxTransferBytes => inner.MaxTransferBytes;

    /// <summary>True when <paramref name="cdb"/> with the given data-out length passes the guard.</summary>
    public static bool IsAllowed(ReadOnlySpan<byte> cdb, int dataOutLength, out string reason)
    {
        if (cdb.IsEmpty)
        {
            reason = "empty CDB";
            return false;
        }

        if (!Allowed.Contains(cdb[0]))
        {
            reason = $"opcode {cdb[0]:X2}h is not on the read-only whitelist";
            return false;
        }

        if (cdb[0] == 0xB6)
        {
            if (cdb.Length < 12 || cdb[8] != 0x00 || dataOutLength != 28)
            {
                reason = "SET STREAMING is only allowed with one type 00h performance descriptor (28 bytes)";
                return false;
            }
        }
        else if (dataOutLength != 0)
        {
            reason = $"opcode {cdb[0]:X2}h may not send data to the drive";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        if (!IsAllowed(cdb, dataOut.Length, out var reason))
        {
            throw new InvalidOperationException($"Read-only guard: {reason}.");
        }

        return inner.Execute(cdb, dataIn, dataOut, timeout);
    }

    /// <inheritdoc />
    public void AcquireExclusive(string appName) =>
        throw new InvalidOperationException("Read-only guard: the benchmark never takes exclusive access.");

    /// <inheritdoc />
    public void ReleaseExclusive()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
