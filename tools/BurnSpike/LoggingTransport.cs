using System.Buffers.Binary;
using System.Globalization;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace BurnSpike;

/// <summary>
/// Decorator that logs every MMC command that ends in CHECK CONDITION (SK/ASC/ASCQ), succeeds with sense data
/// (recovered errors) or throws. Consecutive identical failures (same opcode and sense, e.g. "long write in progress"
/// retries) are collapsed into one line plus a count.
/// <para>Simulation guard: with <see cref="RequireTestWrite"/>, SEND CUE SHEET and WRITE(10) are refused unless the
/// last MODE SELECT of page 05h had the Test Write bit set.</para>
/// <para>With <see cref="Trace"/> (--trace), every command is also logged: opcode, LBA and length (where the CDB has
/// them), duration, status, bytes transferred and sense.</para>
/// <para>ReleaseExclusive failures are logged as warnings and swallowed (<see cref="ReleaseFailure"/>), so they never
/// turn a successful burn into a failure nor mask the original error of a failed one.</para>
/// </summary>
internal sealed class LoggingTransport(IMmcTransport inner) : IMmcTransport
{
    private const byte ModeSelect10 = 0x55;
    private const byte SendCueSheet = 0x5D;
    private const byte Write10 = 0x2A;

    private string? _lastKey;
    private int _repeats;

    /// <summary>Test Write bit of the last MODE SELECT of page 05h; null if none was sent yet.</summary>
    private bool? _lastPage05TestWrite;

    public int MaxTransferBytes => inner.MaxTransferBytes;

    public int Failures { get; private set; }

    /// <summary>Logs every CDB with its duration, status and sense (--trace).</summary>
    public bool Trace { get; set; }

    /// <summary>Simulation guard: refuse cue sheet and writes unless page 05h was selected with Test Write.</summary>
    public bool RequireTestWrite { get; set; }

    /// <summary>True once a WRITE(10) has been sent to the drive.</summary>
    public bool WriteStarted { get; private set; }

    /// <summary>Last ReleaseExclusive failure, if any.</summary>
    public Exception? ReleaseFailure { get; private set; }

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
            ReleaseFailure = ex;
            Log.Exception("[mmc] WARNING: ReleaseExclusive failed (ignored)", ex);
        }
    }

    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        var op = cdb[0];
        Guard(op, cdb, dataOut);

        MmcResult r;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Trace)
        {
            Log.Line($"[trace] > {Name(op)} {Fields(cdb)} cdb={Convert.ToHexString(cdb)} in={dataIn.Length} out={dataOut.Length} timeout={timeout.TotalSeconds:0}s");
        }

        try
        {
            r = inner.Execute(cdb, dataIn, dataOut, timeout);
        }
        catch (Exception ex)
        {
            if (Trace)
            {
                Log.Line(string.Create(CultureInfo.InvariantCulture,
                    $"[trace] < {Name(op)} THREW {ex.GetType().Name} after {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"));
            }

            Flush();
            Failures++;
            Log.Exception($"[mmc] {Name(op)} cdb={Convert.ToHexString(cdb)} threw", ex);
            throw;
        }

        var s = r.Sense;
        if (Trace)
        {
            Log.Line(string.Create(CultureInfo.InvariantCulture,
                $"[trace] < {Name(op)} {(r.Ok ? "OK" : "CHECK")} {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms xfer={r.BytesTransferred} sense={s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2}"));
        }

        if (!r.Ok)
        {
            Failures++;
            var key = string.Create(CultureInfo.InvariantCulture, $"{op:X2}-{s.Key:X2}{s.Asc:X2}{s.Ascq:X2}");
            if (key == _lastKey)
            {
                _repeats++;
            }
            else
            {
                Flush();
                _lastKey = key;
                Log.Error($"[mmc] CHECK {Name(op)} cdb={Convert.ToHexString(cdb)} SK/ASC/ASCQ={s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2} " +
                          $"xfer={r.BytesTransferred} {SenseText.Describe(s, CultureInfo.InvariantCulture)}");
            }

            return r;
        }

        if (_lastKey is not null)
        {
            Flush();
        }

        if (s != default)
        {
            Log.Line($"[mmc] RECOVERED {Name(op)} cdb={Convert.ToHexString(cdb)} SK/ASC/ASCQ={s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2} " +
                     $"xfer={r.BytesTransferred} {SenseText.Describe(s, CultureInfo.InvariantCulture)}");
        }

        if (op == ModeSelect10 && TryPage05TestWrite(dataOut, out var tw))
        {
            _lastPage05TestWrite = tw;
            Log.Line($"[mmc] MODE SELECT page 05h accepted: Test Write = {tw}");
        }

        if (op == Write10)
        {
            WriteStarted = true;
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

    private void Guard(byte op, ReadOnlySpan<byte> cdb, ReadOnlySpan<byte> dataOut)
    {
        if (!RequireTestWrite)
        {
            return;
        }

        // A MODE SELECT of page 05h without Test Write invalidates the state until the drive accepts a new one.
        if (op == ModeSelect10 && TryPage05TestWrite(dataOut, out var tw) && !tw)
        {
            _lastPage05TestWrite = false;
        }

        if ((op == SendCueSheet || op == Write10) && _lastPage05TestWrite != true)
        {
            var msg = $"SAFETY GUARD: {Name(op)} refused in --simulate: the last MODE SELECT page 05h " +
                      $"{(_lastPage05TestWrite is null ? "was never sent" : "did not set Test Write")}. cdb={Convert.ToHexString(cdb)}";
            Log.Error(msg);
            throw new InvalidOperationException(msg);
        }
    }

    /// <summary>Parses a MODE SELECT(10) parameter list; true if it carries page 05h, with its Test Write bit.</summary>
    private static bool TryPage05TestWrite(ReadOnlySpan<byte> data, out bool testWrite)
    {
        testWrite = false;
        if (data.Length < 8)
        {
            return false;
        }

        var start = 8 + BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (data.Length < start + 3 || (data[start] & 0x3F) != 0x05)
        {
            return false;
        }

        testWrite = (data[start + 2] & 0x10) != 0;
        return true;
    }

    // LBA / length of the read/write commands, for the trace.
    private static string Fields(ReadOnlySpan<byte> cdb) => cdb[0] switch
    {
        0xBE when cdb.Length >= 12 => string.Create(CultureInfo.InvariantCulture,
            $"lba={BinaryPrimitives.ReadInt32BigEndian(cdb[2..])} len={(cdb[6] << 16) | (cdb[7] << 8) | cdb[8]} flags={cdb[9]:X2}"),
        0x2A or 0x28 when cdb.Length >= 10 => string.Create(CultureInfo.InvariantCulture,
            $"lba={BinaryPrimitives.ReadInt32BigEndian(cdb[2..])} len={BinaryPrimitives.ReadUInt16BigEndian(cdb[7..])}"),
        0x43 when cdb.Length >= 10 => string.Create(CultureInfo.InvariantCulture, $"format={cdb[2] & 0x0F} track={cdb[6]}"),
        _ => string.Empty,
    };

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
