using System.Buffers.Binary;

namespace MusicBurner.Optical.Mmc;

/// <summary>READ BUFFER CAPACITY result: drive buffer size and free (blank) bytes.</summary>
public readonly record struct BufferCapacity(long Length, long Blank);

/// <summary>
/// Typed MMC commands over an <see cref="IMmcTransport"/>. Every method throws <see cref="OpticalException"/> carrying
/// the sense data and <see cref="SenseText.Describe"/> as message when the drive reports CHECK CONDITION.
/// Data transfers never exceed <see cref="IMmcTransport.MaxTransferBytes"/>.
/// </summary>
public sealed class MmcDevice(IMmcTransport t)
{
    /// <summary>Timeout for queries and short commands.</summary>
    public static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Timeout for one WRITE(10).</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Timeout for commands that may spin up or calibrate the drive.</summary>
    public static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Default timeout for BLANK (minimal blank takes ~1–2 min; a margin for slow drives).</summary>
    public static readonly TimeSpan BlankTimeout = TimeSpan.FromMinutes(20);

    /// <summary>Sense of the last command if it completed with RECOVERED ERROR (SK 1h); null otherwise.</summary>
    public MmcSense? LastRecovered { get; private set; }

    /// <summary>The underlying transport.</summary>
    public IMmcTransport Transport { get; } = t ?? throw new ArgumentNullException(nameof(t));

    /// <summary>TEST UNIT READY.</summary>
    public void TestUnitReady() => NoData(Cdb.TestUnitReady(), QueryTimeout);

    /// <summary>INQUIRY (standard data, 96 bytes).</summary>
    public byte[] Inquiry() => In(Cdb.Inquiry(96), 96, QueryTimeout);

    /// <summary>GET CONFIGURATION from <paramref name="startFeature"/>. <paramref name="requestType"/>: 0 = all features,
    /// 1 = current ones, 2 = only the starting feature. The allocation is capped to the transfer limit.</summary>
    public byte[] GetConfiguration(ushort startFeature, byte requestType = 0, int allocation = 0x8000)
    {
        var alloc = Cap(allocation);
        return In(Cdb.GetConfiguration(startFeature, requestType, (ushort)alloc), alloc, QueryTimeout);
    }

    /// <summary>GET EVENT STATUS NOTIFICATION, polled, media class (10h).</summary>
    public byte[] GetMediaEventStatus() => In(Cdb.GetEventStatusNotification(0x10, 8), 8, QueryTimeout);

    /// <summary>READ DISC INFORMATION (standard disc information, 34 bytes).</summary>
    public byte[] ReadDiscInformation() => In(Cdb.ReadDiscInformation(34), 34, QueryTimeout);

    /// <summary>READ TOC/PMA/ATIP format 4 (ATIP), MSF addressing.</summary>
    public byte[] ReadAtip() => In(Cdb.ReadToc(4, 0, msf: true, 28), 28, QueryTimeout);

    /// <summary>READ TOC/PMA/ATIP with the given <paramref name="format"/> and track/session, LBA addressing
    /// (formats 2 and 5 are MSF/packs regardless). <paramref name="timeout"/> defaults to <see cref="QueryTimeout"/>.</summary>
    public byte[] ReadToc(byte format, byte track, TimeSpan? timeout = null)
    {
        var alloc = Cap(0xFFFE);
        return In(Cdb.ReadToc(format, track, msf: format is 2, (ushort)alloc), alloc, timeout ?? QueryTimeout);
    }

    /// <summary>
    /// Write speeds (kB/s, descending, distinct) for the loaded disc: GET PERFORMANCE type 03h; if that fails or
    /// lists none, the write speed descriptors of mode page 2Ah. Empty if neither works.
    /// </summary>
    public IReadOnlyList<int> GetWriteSpeeds()
    {
        var speeds = new List<int>();
        try
        {
            const int max = 32;
            var alloc = Cap(8 + 16 * max);
            var r = In(Cdb.GetPerformanceWriteSpeed((ushort)((alloc - 8) / 16)), alloc, QueryTimeout);
            if (r.Length >= 8)
            {
                var len = (long)BinaryPrimitives.ReadUInt32BigEndian(r) + 4;
                var end = (int)Math.Min(len, r.Length);
                for (var o = 8; o + 16 <= end; o += 16)
                {
                    speeds.Add((int)BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(o + 12)));
                }
            }
        }
        catch (OpticalException)
        {
            // Fall back to page 2Ah below.
        }

        if (speeds.Count(s => s > 0) == 0)
        {
            speeds.Clear();
            try
            {
                var p = ModeSense(0x2A);

                // Page 2Ah: bytes 30–31 = number of write speed performance descriptors, 4-byte descriptors from
                // byte 32 with the write speed in bytes 2–3.
                if (p.Length >= 32)
                {
                    var n = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(30));
                    for (var i = 0; i < n && 32 + 4 * i + 4 <= p.Length; i++)
                    {
                        speeds.Add(BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(32 + 4 * i + 2)));
                    }
                }
            }
            catch (OpticalException)
            {
                // No speed information available.
            }
        }

        return speeds.Where(s => s > 0).Distinct().OrderDescending().ToList();
    }

    /// <summary>MODE SENSE(10) of the current values of <paramref name="page"/>; returns the page alone (from the page
    /// code byte to the end of the page), skipping the header and any block descriptors.</summary>
    public byte[] ModeSense(byte page)
    {
        var alloc = Cap(512);
        var r = In(Cdb.ModeSense10(page, (ushort)alloc), alloc, QueryTimeout);
        if (r.Length < 8)
        {
            throw new OpticalException($"MODE SENSE page {page:X2}h: short response");
        }

        var dataLen = BinaryPrimitives.ReadUInt16BigEndian(r) + 2;
        var blockDescLen = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(6));
        var start = 8 + blockDescLen;
        if (start + 2 > Math.Min(dataLen, r.Length))
        {
            throw new OpticalException($"MODE SENSE page {page:X2}h: page missing");
        }

        var pageLen = Math.Min(r[start + 1] + 2, Math.Min(dataLen, r.Length) - start);
        return r.AsSpan(start, pageLen).ToArray();
    }

    /// <summary>MODE SELECT(10) of one page: prepends an 8-byte header with no block descriptors and clears the
    /// PS/SPF bits, as SPC-4 requires for MODE SELECT.</summary>
    public void ModeSelect(ReadOnlySpan<byte> page)
    {
        var data = new byte[8 + page.Length];
        page.CopyTo(data.AsSpan(8));
        data[8] &= 0x3F;
        Out(Cdb.ModeSelect10((ushort)data.Length), data, LongTimeout);
    }

    /// <summary>SET CD SPEED in kB/s (0xFFFF or more = maximum).</summary>
    public void SetCdSpeed(int readKBs, int writeKBs) => NoData(Cdb.SetCdSpeed(readKBs, writeKBs), LongTimeout);

    /// <summary>CD capabilities page 2Ah, parsed (<see cref="CdCapabilities.Parse"/>).</summary>
    public CdCapabilities ReadCdCapabilities() => CdCapabilities.Parse(ModeSense(0x2A));

    /// <summary>GET PERFORMANCE type 00h, nominal read performance from <paramref name="startLba"/>.</summary>
    public IReadOnlyList<PerformanceExtent> GetReadPerformance(int startLba = 0)
    {
        const int max = 16;
        var alloc = Cap(8 + 16 * max);
        var r = In(Cdb.GetPerformanceRead(startLba, (ushort)((alloc - 8) / 16)), alloc, QueryTimeout);
        return StreamingPerformance.ParsePerformance(r);
    }

    /// <summary>SET STREAMING with one performance descriptor (<see cref="StreamingPerformance.Descriptor"/>).</summary>
    public void SetStreaming(ReadOnlySpan<byte> performanceDescriptor)
    {
        if (performanceDescriptor.Length != StreamingPerformance.DescriptorLength)
        {
            throw new ArgumentException("A performance descriptor is 28 bytes.", nameof(performanceDescriptor));
        }

        Out(Cdb.SetStreaming((ushort)performanceDescriptor.Length), performanceDescriptor, LongTimeout);
    }

    /// <summary>READ CD MSF of user data (as <see cref="ReadCd"/>, addressed by MSF).</summary>
    public int ReadCdMsf(int lba, int sectors, bool c2, Span<byte> dest)
    {
        var size = sectors * (2352 + (c2 ? 294 : 0));
        if (dest.Length < size)
        {
            throw new ArgumentException("Destination too small", nameof(dest));
        }

        return Run(Cdb.ReadCdMsf(lba, sectors, c2), dest[..size], default, LongTimeout);
    }

    /// <summary>SEND OPC INFORMATION with DoOpc=1 (the drive calibrates laser power now).</summary>
    public void SendOpc() => NoData(Cdb.SendOpcInformation(), LongTimeout);

    /// <summary>PREVENT ALLOW MEDIUM REMOVAL.</summary>
    public void PreventRemoval(bool prevent) => NoData(Cdb.PreventAllowMediumRemoval(prevent), QueryTimeout);

    /// <summary>START STOP UNIT: eject (LoEj, stop) or load (LoEj, start).</summary>
    public void StartStop(bool eject) => NoData(Cdb.StartStopUnit(eject), LongTimeout);

    /// <summary>SEND CUE SHEET.</summary>
    public void SendCueSheet(ReadOnlySpan<byte> cueSheet) => Out(Cdb.SendCueSheet(cueSheet.Length), cueSheet, LongTimeout);

    /// <summary>WRITE(10) of <paramref name="sectors"/> blocks at <paramref name="lba"/> (block size implied by the
    /// cue sheet: 96 bytes in a CD-Text lead-in, 2352 in the program area).</summary>
    public void Write10(int lba, int sectors, ReadOnlySpan<byte> data) => Out(Cdb.Write10(lba, sectors), data, WriteTimeout);

    /// <summary>READ CD of user data (2352 bytes/sector, plus 294 C2 bytes when <paramref name="c2"/>) into
    /// <paramref name="dest"/>; returns the bytes transferred.</summary>
    public int ReadCd(int lba, int sectors, bool c2, Span<byte> dest)
    {
        var size = sectors * (2352 + (c2 ? 294 : 0));
        if (dest.Length < size)
        {
            throw new ArgumentException("Destination too small", nameof(dest));
        }

        return Run(Cdb.ReadCd(lba, sectors, c2), dest[..size], default, LongTimeout);
    }

    /// <summary>READ BUFFER CAPACITY (bytes).</summary>
    public BufferCapacity ReadBufferCapacity()
    {
        var r = In(Cdb.ReadBufferCapacity(12), 12, QueryTimeout);
        return r.Length < 12
            ? default
            : new BufferCapacity(BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(4)),
                                 BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(8)));
    }

    /// <summary>SYNCHRONIZE CACHE; in SAO the drive writes the lead-out meanwhile, hence the caller-chosen timeout.</summary>
    public void SynchronizeCache(TimeSpan timeout) => NoData(Cdb.SynchronizeCache(), timeout);

    /// <summary>BLANK with the given blanking type (1 = minimal).</summary>
    public void Blank(byte type) => Blank(type, BlankTimeout);

    /// <summary>BLANK with the given blanking type and timeout.</summary>
    public void Blank(byte type, TimeSpan timeout) => NoData(Cdb.Blank(type), timeout);

    /// <summary>REQUEST SENSE (fixed format, 18 bytes).</summary>
    public MmcSense RequestSense() => SenseData.Parse(In(Cdb.RequestSense(18), 18, QueryTimeout));

    private int Cap(int allocation) => Math.Max(2, Math.Min(allocation, Transport.MaxTransferBytes) & ~1);

    private void NoData(byte[] cdb, TimeSpan timeout) => Run(cdb, default, default, timeout);

    private void Out(byte[] cdb, ReadOnlySpan<byte> data, TimeSpan timeout) => Run(cdb, default, data, timeout);

    private byte[] In(byte[] cdb, int allocation, TimeSpan timeout)
    {
        var buf = new byte[allocation];
        var n = Run(cdb, buf, default, timeout);
        return buf.AsSpan(0, Math.Clamp(n, 0, allocation)).ToArray();
    }

    private int Run(byte[] cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        LastRecovered = null;
        var r = Transport.Execute(cdb, dataIn, dataOut, timeout);
        if (r.Ok)
        {
            return r.BytesTransferred;
        }

        if (r.Sense.Key == 1)
        {
            // RECOVERED ERROR (SK 1h): the command completed; the drive reports a retry or an adjustment
            // (e.g. ASC 37h ROUNDED PARAMETER), which callers can inspect through LastRecovered.
            LastRecovered = r.Sense;
            return r.BytesTransferred;
        }

        if (r.Sense == default)
        {
            // CHECK CONDITION without usable sense data (or a transport-level failure): no sense to report.
            throw new OpticalException(SenseText.Describe(default), null);
        }

        throw new OpticalException(SenseText.Describe(r.Sense), r.Sense);
    }
}
