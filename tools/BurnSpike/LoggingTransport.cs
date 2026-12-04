using System.Globalization;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace BurnSpike;

/// <summary>
/// Decorator that logs every MMC command that ends in CHECK CONDITION (SK/ASC/ASCQ) or throws. Consecutive identical
/// failures (same opcode and sense, e.g. "long write in progress" retries) are collapsed into one line plus a count.
/// </summary>
internal sealed class LoggingTransport(IMmcTransport inner) : IMmcTransport
{
    private string? _lastKey;
    private int _repeats;

    public int MaxTransferBytes => inner.MaxTransferBytes;

    public int Failures { get; private set; }

    public void AcquireExclusive(string appName)
    {
        try
        {
            inner.AcquireExclusive(appName);
            Log.Line("[mmc] exclusive access acquired");
        }
        catch (Exception ex)
        {
            Flush();
            Log.Exception("[mmc] AcquireExclusive failed", ex);
            throw;
        }
    }

    public void ReleaseExclusive()
    {
        try
        {
            inner.ReleaseExclusive();
        }
        catch (Exception ex)
        {
            Flush();
            Log.Exception("[mmc] ReleaseExclusive failed", ex);
            throw;
        }
    }

    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        MmcResult r;
        try
        {
            r = inner.Execute(cdb, dataIn, dataOut, timeout);
        }
        catch (Exception ex)
        {
            Flush();
            Failures++;
            Log.Exception($"[mmc] {Name(cdb[0])} cdb={Convert.ToHexString(cdb)} threw", ex);
            throw;
        }

        if (!r.Ok)
        {
            Failures++;
            var s = r.Sense;
            var key = string.Create(CultureInfo.InvariantCulture, $"{cdb[0]:X2}-{s.Key:X2}{s.Asc:X2}{s.Ascq:X2}");
            if (key == _lastKey)
            {
                _repeats++;
            }
            else
            {
                Flush();
                _lastKey = key;
                Log.Error($"[mmc] CHECK {Name(cdb[0])} cdb={Convert.ToHexString(cdb)} SK/ASC/ASCQ={s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2} " +
                          $"xfer={r.BytesTransferred} {SenseText.Describe(s, CultureInfo.InvariantCulture)}");
            }
        }
        else if (_lastKey is not null)
        {
            Flush();
        }

        return r;
    }

    /// <summary>Emits the pending "repeated N times" line, if any.</summary>
    public void Flush()
    {
        if (_repeats > 0)
        {
            Log.Error($"[mmc]   (previous CHECK repeated {_repeats} more time(s))");
        }

        _repeats = 0;
        _lastKey = null;
    }

    public void Dispose()
    {
        Flush();
        inner.Dispose();
    }

    private static string Name(byte op) => op switch
    {
        0x00 => "TEST UNIT READY",
        0x03 => "REQUEST SENSE",
        0x12 => "INQUIRY",
        0x1B => "START STOP UNIT",
        0x1E => "PREVENT ALLOW MEDIUM REMOVAL",
        0x2A => "WRITE(10)",
        0x35 => "SYNCHRONIZE CACHE",
        0x43 => "READ TOC/PMA/ATIP",
        0x46 => "GET CONFIGURATION",
        0x4A => "GET EVENT STATUS NOTIFICATION",
        0x51 => "READ DISC INFORMATION",
        0x54 => "SEND OPC INFORMATION",
        0x55 => "MODE SELECT(10)",
        0x5A => "MODE SENSE(10)",
        0x5C => "READ BUFFER CAPACITY",
        0x5D => "SEND CUE SHEET",
        0xA1 => "BLANK",
        0xAC => "GET PERFORMANCE",
        0xBB => "SET CD SPEED",
        0xBE => "READ CD",
        _ => string.Create(CultureInfo.InvariantCulture, $"OP {op:X2}h"),
    };
}
