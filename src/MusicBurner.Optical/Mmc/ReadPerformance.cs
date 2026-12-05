using System.Buffers.Binary;

namespace MusicBurner.Optical.Mmc;

/// <summary>
/// Fields of the CD/DVD capabilities and mechanical status mode page (2Ah) that matter for read speed, as laid out by
/// MMC-3 §5.5.10 (several are obsolete since MMC-5 but still filled by many drives). Speeds are in kB/s (1000 bytes).
/// </summary>
/// <param name="CdDaSupported">Byte 5 bit 0: CD-DA commands (READ CD of audio) supported.</param>
/// <param name="CdDaAccurate">Byte 5 bit 1: CD-DA stream is accurate (can resume without losing position).</param>
/// <param name="C2PointersSupported">Byte 5 bit 4: C2 error pointers supported.</param>
/// <param name="MaxReadKBs">Bytes 8–9: maximum read speed.</param>
/// <param name="BufferKB">Bytes 12–13: buffer size in KiB.</param>
/// <param name="CurrentReadKBs">Bytes 14–15: current read speed.</param>
/// <param name="MaxWriteKBs">Bytes 18–19: maximum write speed.</param>
/// <param name="CurrentWriteKBs">Bytes 20–21 (obsolete), or bytes 28–29 (current write speed selected) when present.</param>
/// <param name="RotationControl">Byte 27 bits 0–1: rotation control selected (0 = CLV/PCAV, 1 = CAV); -1 if absent.</param>
/// <param name="WriteSpeeds">Write speed performance descriptors (bytes 32+, 4 bytes each, speed in bytes 2–3).</param>
public sealed record CdCapabilities(
    bool CdDaSupported,
    bool CdDaAccurate,
    bool C2PointersSupported,
    int MaxReadKBs,
    int BufferKB,
    int CurrentReadKBs,
    int MaxWriteKBs,
    int CurrentWriteKBs,
    int RotationControl,
    IReadOnlyList<int> WriteSpeeds)
{
    /// <summary>
    /// Parses page 2Ah as returned by <see cref="MmcDevice.ModeSense"/> (starting at the page code byte). Fields beyond
    /// the returned length are 0 (or -1 for <see cref="RotationControl"/>). Throws <see cref="ArgumentException"/> when
    /// the buffer is not page 2Ah or is shorter than 16 bytes.
    /// </summary>
    public static CdCapabilities Parse(ReadOnlySpan<byte> page)
    {
        if (page.Length < 16 || (page[0] & 0x3F) != 0x2A)
        {
            throw new ArgumentException("Not a mode page 2Ah of at least 16 bytes.", nameof(page));
        }

        int U16(ReadOnlySpan<byte> p, int o) => o + 2 <= p.Length ? BinaryPrimitives.ReadUInt16BigEndian(p[o..]) : 0;

        var curWrite = U16(page, 20);
        if (page.Length >= 30 && U16(page, 28) != 0)
        {
            curWrite = U16(page, 28);
        }

        var speeds = new List<int>();
        if (page.Length >= 32)
        {
            var n = U16(page, 30);
            for (var i = 0; i < n && 32 + 4 * i + 4 <= page.Length; i++)
            {
                speeds.Add(U16(page, 32 + 4 * i + 2));
            }
        }

        return new CdCapabilities(
            (page[5] & 0x01) != 0,
            (page[5] & 0x02) != 0,
            (page[5] & 0x10) != 0,
            U16(page, 8),
            U16(page, 12),
            U16(page, 14),
            U16(page, 18),
            curWrite,
            page.Length >= 28 ? page[27] & 0x03 : -1,
            speeds);
    }
}

/// <summary>One nominal performance descriptor of GET PERFORMANCE type 00h: speed at the start and the end of an extent.</summary>
public readonly record struct PerformanceExtent(int StartLba, int StartKBs, int EndLba, int EndKBs);

/// <summary>Builders and parsers for the streaming performance commands (MMC-6 §6.8 GET PERFORMANCE, §6.39 SET STREAMING).</summary>
public static class StreamingPerformance
{
    /// <summary>Size of a SET STREAMING performance descriptor (type 00h).</summary>
    public const int DescriptorLength = 28;

    /// <summary>
    /// SET STREAMING performance descriptor (MMC-6 Table 517): byte 0 bit 2 RDD (restore drive defaults), bit 1 Exact,
    /// bit 0 RA (random access); bytes 4–7 start LBA, 8–11 end LBA, 12–15 read size (kB), 16–19 read time (ms), 20–23
    /// write size (kB), 24–27 write time (ms). The requested speed is size/time.
    /// </summary>
    public static byte[] Descriptor(int startLba, int endLba, uint readSizeKB, uint readTimeMs,
                                    uint writeSizeKB, uint writeTimeMs, bool exact = false, bool restoreDefaults = false)
    {
        var d = new byte[DescriptorLength];
        d[0] = (byte)((restoreDefaults ? 0x04 : 0) | (exact ? 0x02 : 0));
        BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(4), startLba);
        BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(8), endLba);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(12), readSizeKB);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(16), readTimeMs);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(20), writeSizeKB);
        BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(24), writeTimeMs);
        return d;
    }

    /// <summary>
    /// Parses a GET PERFORMANCE type 00h response: 8-byte header (bytes 0–3 = performance data length, excluding
    /// itself), then 16-byte descriptors (start LBA, start performance, end LBA, end performance; kB/s).
    /// </summary>
    public static IReadOnlyList<PerformanceExtent> ParsePerformance(ReadOnlySpan<byte> r)
    {
        var list = new List<PerformanceExtent>();
        if (r.Length < 8)
        {
            return list;
        }

        var end = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(r) + 4L, r.Length);
        for (var o = 8; o + 16 <= end; o += 16)
        {
            list.Add(new PerformanceExtent(
                BinaryPrimitives.ReadInt32BigEndian(r[o..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(r[(o + 4)..]),
                BinaryPrimitives.ReadInt32BigEndian(r[(o + 8)..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(r[(o + 12)..])));
        }

        return list;
    }
}
