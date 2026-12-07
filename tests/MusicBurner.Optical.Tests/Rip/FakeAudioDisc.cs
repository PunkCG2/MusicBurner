using System.Buffers.Binary;
using MusicBurner.Optical.Read;

namespace MusicBurner.Optical.Tests.Rip;

/// <summary>
/// <see cref="IMmcTransport"/> serving READ CD (BEh) from a synthetic audio disc of <see cref="LeadOutLba"/> sectors
/// whose drive sample <c>d</c> is <see cref="WriteSample"/>(d). Scriptable per sector: reads that always fail
/// (MEDIUM ERROR 03/11/00), reads whose data differs on chosen disc reads, and C2 flags on chosen disc reads.
/// An optional FIFO cache of <see cref="CacheSectors"/> sectors repeats a sector's last answer, without reading the
/// disc again, until enough other sectors have been read to evict it. Every READ CD is logged in
/// <see cref="Requests"/>. A READ CD outside [0, lead-out) fails with ILLEGAL REQUEST 05/21/00.
/// </summary>
public sealed class FakeAudioDisc(long leadOutLba) : IMmcTransport
{
    private const int Audio = CdAudioReader.AudioBytes;
    private const int C2 = CdAudioReader.C2Bytes;

    private readonly Dictionary<long, Func<int, bool>> _failing = [];
    private readonly Dictionary<long, int> _attempts = [];
    private readonly Dictionary<long, Func<int, bool>> _silent = [];
    private readonly Dictionary<long, Func<int, bool>> _corrupt = [];
    private readonly Dictionary<long, Func<int, bool>> _c2 = [];
    private readonly Dictionary<long, int> _discReads = [];
    private readonly Dictionary<long, byte[]> _cache = [];
    private readonly Queue<long> _cacheOrder = new();

    /// <summary>First sector past the readable area.</summary>
    public long LeadOutLba { get; } = leadOutLba;

    /// <inheritdoc />
    public int MaxTransferBytes { get; set; } = 65536;

    /// <summary>Sectors kept by the drive cache (0 = no cache).</summary>
    public int CacheSectors { get; set; }

    /// <summary>Every READ CD, in order: start LBA and sector count.</summary>
    public List<(long Lba, int Count)> Requests { get; } = [];

    /// <summary>Called before each READ CD (e.g. to cancel a token mid-read).</summary>
    public Action<long>? OnRead { get; set; }

    /// <summary>Every command, in order (a copy of its CDB), READ CD included.</summary>
    public List<byte[]> Commands { get; } = [];

    /// <summary>
    /// Byte 4 of the feature 001Eh (CD Read) descriptor returned by GET CONFIGURATION (46h); null: GET CONFIGURATION
    /// succeeds with no data (feature not reported).
    /// </summary>
    public byte? CdReadFeature { get; set; }

    /// <summary>
    /// When set, the first READ CD touching this LBA or a later one finds the disc removed: it and every later command
    /// fail with NOT READY, MEDIUM NOT PRESENT (02/3A/00).
    /// </summary>
    public long? RemovedAtLba { get; set; }

    /// <summary>True once the disc was removed (<see cref="RemovedAtLba"/>).</summary>
    public bool Removed { get; private set; }

    /// <summary>Writes drive sample <paramref name="d"/> (left, right as s16 little-endian) into 4 bytes.</summary>
    public static void WriteSample(long d, Span<byte> dest)
    {
        BinaryPrimitives.WriteInt16LittleEndian(dest, unchecked((short)(d * 31 + 7)));
        BinaryPrimitives.WriteInt16LittleEndian(dest[2..], unchecked((short)((d * 17) ^ 0x5A5A)));
    }

    /// <summary>Makes every READ CD touching <paramref name="lba"/> fail.</summary>
    public FakeAudioDisc FailAlways(long lba) => FailOn(lba, _ => true);

    /// <summary>Makes the READ CDs touching <paramref name="lba"/> fail on the attempts (1-based count of READ CDs
    /// covering that sector, failed ones included) where <paramref name="onAttempt"/> holds.</summary>
    public FakeAudioDisc FailOn(long lba, Func<int, bool> onAttempt)
    {
        _failing[lba] = onAttempt;
        return this;
    }

    /// <summary>Returns silence (all zeros, no error) for <paramref name="lba"/> on the disc reads where
    /// <paramref name="onRead"/> holds.</summary>
    public FakeAudioDisc Silence(long lba, Func<int, bool> onRead)
    {
        _silent[lba] = onRead;
        return this;
    }

    /// <summary>Returns garbage (different for every disc read) for <paramref name="lba"/> on the disc reads
    /// (1-based count of disc reads of that sector) where <paramref name="onRead"/> holds.</summary>
    public FakeAudioDisc Corrupt(long lba, Func<int, bool> onRead)
    {
        _corrupt[lba] = onRead;
        return this;
    }

    /// <summary>Flags every C2 bit of <paramref name="lba"/> on the disc reads where <paramref name="onRead"/> holds
    /// (data stays correct).</summary>
    public FakeAudioDisc C2Errors(long lba, Func<int, bool> onRead)
    {
        _c2[lba] = onRead;
        return this;
    }

    /// <summary>Number of READ CDs whose range covers <paramref name="lba"/>.</summary>
    public int RequestsCovering(long lba) => Requests.Count(r => lba >= r.Lba && lba < r.Lba + r.Count);

    /// <inheritdoc />
    public void AcquireExclusive(string appName)
    {
    }

    /// <inheritdoc />
    public void ReleaseExclusive()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <inheritdoc />
    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        Commands.Add(cdb.ToArray());
        if (Removed)
        {
            return new MmcResult(false, new MmcSense(2, 0x3A, 0x00), 0);
        }

        if (cdb[0] == 0x46 && CdReadFeature is { } feature)
        {
            // Feature header (8 bytes) + descriptor 001Eh: code, version/flags, additional length 4, byte 4 = flags.
            byte[] reply = [0, 0, 0, 12, 0, 0, 0, 0, 0x00, 0x1E, 0x08, 0x04, feature, 0, 0, 0];
            var len = Math.Min(reply.Length, dataIn.Length);
            reply.AsSpan(0, len).CopyTo(dataIn);
            return new MmcResult(true, default, len);
        }

        if (cdb[0] != 0xBE)
        {
            return new MmcResult(true, default, 0);
        }

        long lba = BinaryPrimitives.ReadInt32BigEndian(cdb[2..]);
        var n = (cdb[6] << 16) | (cdb[7] << 8) | cdb[8];
        var withC2 = (cdb[9] & 0x02) != 0;
        Requests.Add((lba, n));
        OnRead?.Invoke(lba);

        if (RemovedAtLba is { } removedAt && lba + n > removedAt)
        {
            Removed = true;
            return new MmcResult(false, new MmcSense(2, 0x3A, 0x00), 0);
        }

        if (lba < 0 || lba + n > LeadOutLba)
        {
            return new MmcResult(false, new MmcSense(5, 0x21, 0x00), 0);
        }

        var fail = false;
        for (var s = lba; s < lba + n; s++)
        {
            if (_failing.TryGetValue(s, out var when))
            {
                var attempt = _attempts[s] = _attempts.GetValueOrDefault(s) + 1;
                fail |= when(attempt);
            }
        }

        if (fail)
        {
            return new MmcResult(false, new MmcSense(3, 0x11, 0x00), 0);
        }

        var size = Audio + (withC2 ? C2 : 0);
        for (var i = 0; i < n; i++)
        {
            var sector = Sector(lba + i);
            sector.AsSpan(0, size).CopyTo(dataIn[(i * size)..]);
        }

        return new MmcResult(true, default, n * size);
    }

    // Audio + C2 pointers of one sector: from the cache when present, else a fresh disc read (then cached).
    private byte[] Sector(long lba)
    {
        if (_cache.TryGetValue(lba, out var cached))
        {
            return cached;
        }

        var read = _discReads[lba] = _discReads.GetValueOrDefault(lba) + 1;
        var data = new byte[Audio + C2];
        if (_silent.TryGetValue(lba, out var silent) && silent(read))
        {
            // Zeros: data stays all zero.
        }
        else if (_corrupt.TryGetValue(lba, out var corrupt) && corrupt(read))
        {
            var x = (uint)(lba * 7919 + read * 104729 + 1);
            for (var i = 0; i < Audio; i++)
            {
                x = x * 1664525 + 1013904223;
                data[i] = (byte)(x >> 24);
            }
        }
        else
        {
            for (var i = 0; i < 588; i++)
            {
                WriteSample(lba * 588 + i, data.AsSpan(i * 4));
            }
        }

        if (_c2.TryGetValue(lba, out var c2) && c2(read))
        {
            data.AsSpan(Audio).Fill(0xFF);
        }

        if (CacheSectors > 0)
        {
            _cache[lba] = data;
            _cacheOrder.Enqueue(lba);
            while (_cacheOrder.Count > CacheSectors)
            {
                _cache.Remove(_cacheOrder.Dequeue());
            }
        }

        return data;
    }
}
