using System.Buffers.Binary;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace QProbe;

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

/// <summary>CDBs of the commands only the read bench sends (the app never does).</summary>
public static class BenchCdb
{
    /// <summary>GET PERFORMANCE (ACh, 12 bytes), type 00h (performance data), nominal read performance: byte 1 =
    /// Data Type (Tolerance 10b = 10 %, Write = 0, Except = 00b), bytes 2–5 = starting LBA, bytes 8–9 = maximum number
    /// of descriptors, byte 10 = type.</summary>
    public static byte[] GetPerformanceRead(int startLba, ushort maxDescriptors)
    {
        var c = new byte[12];
        c[0] = 0xAC;
        c[1] = 0x10;
        BinaryPrimitives.WriteInt32BigEndian(c.AsSpan(2), startLba);
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(8), maxDescriptors);
        c[10] = 0x00;
        return c;
    }

    /// <summary>SET STREAMING (B6h, 12 bytes): byte 8 = type (00h = performance descriptor), bytes 9–10 = parameter
    /// list length.</summary>
    public static byte[] SetStreaming(ushort parameterListLength)
    {
        var c = new byte[12];
        c[0] = 0xB6;
        c[8] = 0x00;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(9), parameterListLength);
        return c;
    }

    /// <summary>READ CD MSF (B9h, 12 bytes): bytes 3–5 = starting MSF, 6–8 = ending MSF (exclusive), byte 9 as in
    /// <see cref="Cdb.ReadCd"/>. Reads <paramref name="sectors"/> sectors from program-area <paramref name="lba"/>.</summary>
    public static byte[] ReadCdMsf(int lba, int sectors, bool c2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lba, -150);
        ArgumentOutOfRangeException.ThrowIfNegative(sectors);
        var c = new byte[12];
        c[0] = 0xB9;
        var (m0, s0, f0) = Msf.FromLba(lba);
        var (m1, s1, f1) = Msf.FromLba((long)lba + sectors);
        c[3] = m0;
        c[4] = s0;
        c[5] = f0;
        c[6] = m1;
        c[7] = s1;
        c[8] = f1;
        c[9] = (byte)(0x10 | (c2 ? 0x02 : 0x00));
        return c;
    }
}

/// <summary>The read bench's own commands, sent through <see cref="MmcDevice.Transport"/>.</summary>
public static class BenchCommands
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(60);

    /// <summary>GET PERFORMANCE type 00h, nominal read performance from <paramref name="startLba"/>.</summary>
    public static IReadOnlyList<PerformanceExtent> GetReadPerformance(this MmcDevice dev, int startLba = 0)
    {
        ArgumentNullException.ThrowIfNull(dev);
        const int max = 16;
        var alloc = Math.Max(2, Math.Min(8 + 16 * max, dev.Transport.MaxTransferBytes) & ~1);
        var buf = new byte[alloc];
        var n = Run(dev, BenchCdb.GetPerformanceRead(startLba, (ushort)((alloc - 8) / 16)), buf, default, QueryTimeout);
        return StreamingPerformance.ParsePerformance(buf.AsSpan(0, Math.Clamp(n, 0, alloc)));
    }

    /// <summary>SET STREAMING with one performance descriptor (<see cref="StreamingPerformance.Descriptor"/>).</summary>
    public static void SetStreaming(this MmcDevice dev, ReadOnlySpan<byte> performanceDescriptor)
    {
        ArgumentNullException.ThrowIfNull(dev);
        if (performanceDescriptor.Length != StreamingPerformance.DescriptorLength)
        {
            throw new ArgumentException("A performance descriptor is 28 bytes.", nameof(performanceDescriptor));
        }

        Run(dev, BenchCdb.SetStreaming((ushort)performanceDescriptor.Length), default, performanceDescriptor, LongTimeout);
    }

    /// <summary>READ CD MSF of user data (as <see cref="MmcDevice.ReadCd"/>, addressed by MSF).</summary>
    public static int ReadCdMsf(this MmcDevice dev, int lba, int sectors, bool c2, Span<byte> dest)
    {
        ArgumentNullException.ThrowIfNull(dev);
        var size = sectors * (2352 + (c2 ? 294 : 0));
        if (dest.Length < size)
        {
            throw new ArgumentException("Destination too small", nameof(dest));
        }

        return Run(dev, BenchCdb.ReadCdMsf(lba, sectors, c2), dest[..size], default, LongTimeout);
    }

    // As MmcDevice.Run: a RECOVERED ERROR (sense key 1) counts as done; any other failure throws.
    private static int Run(MmcDevice dev, byte[] cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        var r = dev.Transport.Execute(cdb, dataIn, dataOut, timeout);
        if (r.Ok || r.Sense.Key == 1)
        {
            return r.BytesTransferred;
        }

        throw new OpticalException(SenseText.Describe(r.Sense), r.Sense == default ? null : r.Sense);
    }
}
