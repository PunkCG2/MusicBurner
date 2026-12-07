using System.Globalization;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Read;

/// <summary>READ CD in chunks bounded by the transfer limit, with one reusable buffer and per-sector retries.</summary>
public sealed class CdAudioReader
{
    /// <summary>Bytes of audio per sector.</summary>
    public const int AudioBytes = 2352;

    /// <summary>Bytes of C2 error pointers per sector.</summary>
    public const int C2Bytes = 294;

    private readonly MmcDevice _dev;
    private readonly byte[] _buf;
    private readonly TimeProvider _time;
    private readonly TimeSpan _stallTimeout;
    private readonly int _maxNoSense;
    private readonly Action<TimeSpan> _delay;
    private readonly string _operation;
    private TimeSpan _failing; // time spent in failed READ CDs since the last successful one
    private int _noSense;      // consecutive failures without sense data

    /// <summary>Creates a reader for <paramref name="dev"/>.</summary>
    /// <param name="dev">Drive to read from.</param>
    /// <param name="c2">Whether to request C2 error pointers (when the caller asks for them).</param>
    /// <param name="time">Clock for the stall guard.</param>
    /// <param name="stallTimeout">Time in failed READ CDs since the last success that ends the read.</param>
    /// <param name="maxNoSense">Consecutive failures without sense data that end the read (at least 1).</param>
    /// <param name="delay">Sleep used while waiting for a NOT READY drive.</param>
    /// <param name="operation">Name of the operation, used as the prefix of the stall message.</param>
    public CdAudioReader(MmcDevice dev, bool c2, TimeProvider time, TimeSpan stallTimeout, int maxNoSense,
                         Action<TimeSpan> delay, string operation = "Verification")
    {
        _dev = dev;
        _time = time;
        _delay = delay;
        _operation = operation;
        _stallTimeout = stallTimeout;
        _maxNoSense = Math.Max(1, maxNoSense);
        C2 = c2;
        ChunkSectors = Math.Max(1, dev.Transport.MaxTransferBytes / (AudioBytes + (c2 ? C2Bytes : 0)));
        _buf = new byte[ChunkSectors * (AudioBytes + C2Bytes)];
    }

    /// <summary>Sectors per READ CD; fits the transfer limit with C2 if C2 was enabled at construction.</summary>
    public int ChunkSectors { get; }

    /// <summary>True while READ CD is issued with C2 error pointers.</summary>
    public bool C2 { get; private set; }

    /// <summary>
    /// Reads <paramref name="n"/> (≤ <see cref="ChunkSectors"/>) sectors from <paramref name="lba"/>: audio into
    /// <paramref name="audio"/> (n·2352), C2 pointers into <paramref name="c2Flags"/> (n·294, zero without C2; may
    /// be empty). A chunk that fails with sense key 2/3/4/0Bh or transfers short is re-read sector by sector;
    /// sectors that still fail or come back short are flagged in <paramref name="unreadable"/> and zeroed. A failure
    /// without sense data (command timeout, transport error) flags the rest of the chunk unreadable without
    /// per-sector retries: each retry could wait for the full command timeout. Sense key 5 with C2 disables C2 and
    /// re-reads without it. Other errors propagate. Throws <see cref="OpticalException"/> when the failed READ CDs
    /// since the last success exceed the stall timeout, or after too many consecutive failures without sense.
    /// A lost disc (02/3Ah, 06/28h, 06/29h) throws <see cref="MediumLostException"/> at once. NOT READY 02/04h
    /// waits for the drive (<see cref="ReadyWaiter"/>, bounded) and re-reads the chunk once; a second failure flags
    /// the rest of the chunk unreadable without per-sector retries.
    /// </summary>
    public void Read(long lba, int n, bool wantC2, Span<byte> audio, Span<byte> c2Flags, Span<bool> unreadable,
                     CancellationToken ct)
    {
        unreadable[..n].Clear();
        if (!c2Flags.IsEmpty)
        {
            c2Flags.Clear();
        }

        var useC2 = wantC2 && C2;
        var size = AudioBytes + (useC2 ? C2Bytes : 0);
        int got;
        var noRetries = false; // flag the rest of the chunk unreadable without per-sector retries
        var started = _time.GetTimestamp();
        try
        {
            got = ReadCd(lba, n, useC2, _buf);
            Succeeded();
        }
        catch (OpticalException ex) when (useC2 && ex.Sense is { Key: 5 })
        {
            C2 = false;
            Read(lba, n, wantC2, audio, c2Flags, unreadable, ct);
            return;
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 2, Asc: 0x04 })
        {
            // NOT READY (becoming ready, operation in progress…): wait for the drive, then read the chunk again.
            Failed(started, lba, ex);
            WaitUntilReady(lba, ct);
            started = _time.GetTimestamp();
            try
            {
                got = ReadCd(lba, n, useC2, _buf);
                Succeeded();
            }
            catch (OpticalException again) when (IsSectorFailure(again))
            {
                Failed(started, lba, again);
                got = 0;
                noRetries = true;
            }
        }
        catch (OpticalException ex) when (IsSectorFailure(ex))
        {
            Failed(started, lba, ex);
            got = 0;
            noRetries = ex.Sense is null;
        }

        for (var s = Math.Min(got / size, n); s < n; s++)
        {
            ct.ThrowIfCancellationRequested();
            var sector = _buf.AsSpan(s * size, size);
            if (noRetries)
            {
                unreadable[s] = true;
            }
            else
            {
                var t0 = _time.GetTimestamp();
                try
                {
                    if (ReadCd(lba + s, 1, useC2, sector) < size)
                    {
                        unreadable[s] = true;
                    }

                    Succeeded();
                }
                catch (OpticalException ex) when (IsSectorFailure(ex))
                {
                    Failed(t0, lba + s, ex);
                    unreadable[s] = true;
                    noRetries = ex.Sense is null;
                }
            }

            if (unreadable[s])
            {
                sector.Clear();
            }
        }

        for (var s = 0; s < n; s++)
        {
            _buf.AsSpan(s * size, AudioBytes).CopyTo(audio[(s * AudioBytes)..]);
            if (useC2 && !c2Flags.IsEmpty)
            {
                _buf.AsSpan(s * size + AudioBytes, C2Bytes).CopyTo(c2Flags[(s * C2Bytes)..]);
            }
        }
    }

    // READ CD; a lost disc becomes a MediumLostException (never retried).
    private int ReadCd(long lba, int n, bool c2, Span<byte> dest)
    {
        try
        {
            return _dev.ReadCd((int)lba, n, c2, dest);
        }
        catch (OpticalException ex) when (MediumLostException.From(ex.Sense, $"READ CD at LBA {lba}") is { } lost)
        {
            throw lost;
        }
    }

    // Bounded wait (ReadyWaiter, ~20 s) after NOT READY; no medium is a lost disc. A drive that stays not ready
    // makes ReadyWaiter throw, which ends the read (verification or playback) with that exception.
    private void WaitUntilReady(long lba, CancellationToken ct)
    {
        if (ReadyWaiter.Wait(_dev, _delay, ct) == ReadyState.NoMedium)
        {
            throw new MediumLostException(MediumLostException.NoMedium, string.Create(CultureInfo.InvariantCulture,
                $"No disc in the drive (TEST UNIT READY after NOT READY at LBA {lba})."));
        }
    }

    private void Succeeded()
    {
        _failing = TimeSpan.Zero;
        _noSense = 0;
    }

    // Accounts a failed READ CD started at `started`; throws when the drive looks gone or stuck.
    private void Failed(long started, long lba, OpticalException ex)
    {
        _failing += _time.GetElapsedTime(started);
        _noSense = ex.Sense is null ? _noSense + 1 : 0;
        if (_noSense >= _maxNoSense)
        {
            throw new OpticalException(string.Create(CultureInfo.InvariantCulture,
                $"Drive error: {_noSense} consecutive READ CD failures without sense data (last at LBA {lba}): {ex.Message}"));
        }

        if (_failing >= _stallTimeout)
        {
            throw new OpticalException(string.Create(CultureInfo.InvariantCulture,
                $"{_operation} stalled: READ CD has kept failing for {_failing.TotalSeconds:0} s since the last success (last failure at LBA {lba})."));
        }
    }

    // NOT READY, MEDIUM ERROR, HARDWARE ERROR, ABORTED COMMAND.
    private static bool IsReadFailure(MmcSense? s) => s is { Key: 2 or 3 or 4 or 0x0B };

    // A failure that makes sectors unreadable (with or without sense data), never a lost disc.
    private static bool IsSectorFailure(OpticalException ex) =>
        ex is not MediumLostException && (IsReadFailure(ex.Sense) || ex.Sense is null);
}
