using System.Buffers.Binary;

namespace MusicBurner.Optical.Mmc;

/// <summary>
/// Builders for the MMC/SPC command descriptor blocks used by the burner. Layouts follow MMC-6 (INCITS 468-2010)
/// clause 6 and SPC-4; multi-byte fields are big-endian and LBAs are signed (two's complement in the lead-in).
/// </summary>
public static class Cdb
{
    /// <summary>TEST UNIT READY (00h, 6 bytes).</summary>
    public static byte[] TestUnitReady() => new byte[6];

    /// <summary>REQUEST SENSE (03h, 6 bytes): byte 4 = allocation length.</summary>
    public static byte[] RequestSense(byte allocation = 18) => [0x03, 0, 0, 0, allocation, 0];

    /// <summary>INQUIRY (12h, 6 bytes): bytes 3–4 = allocation length.</summary>
    public static byte[] Inquiry(ushort allocation = 96)
    {
        var c = new byte[6];
        c[0] = 0x12;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(3), allocation);
        return c;
    }

    /// <summary>GET CONFIGURATION (46h, 10 bytes): byte 1 bits 0–1 = RT, bytes 2–3 = starting feature,
    /// bytes 7–8 = allocation length.</summary>
    public static byte[] GetConfiguration(ushort startFeature, byte requestType, ushort allocation)
    {
        var c = new byte[10];
        c[0] = 0x46;
        c[1] = (byte)(requestType & 0x03);
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(2), startFeature);
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>GET EVENT STATUS NOTIFICATION (4Ah, 10 bytes), polled: byte 4 = notification class request
    /// (10h = media), bytes 7–8 = allocation length.</summary>
    public static byte[] GetEventStatusNotification(byte classRequest, ushort allocation)
    {
        var c = new byte[10];
        c[0] = 0x4A;
        c[1] = 0x01;
        c[4] = classRequest;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>READ DISC INFORMATION (51h, 10 bytes), data type 000b (standard disc information).</summary>
    public static byte[] ReadDiscInformation(ushort allocation = 34)
    {
        var c = new byte[10];
        c[0] = 0x51;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>READ TOC/PMA/ATIP (43h, 10 bytes): byte 1 bit 1 = MSF, byte 2 bits 0–3 = format,
    /// byte 6 = track/session number, bytes 7–8 = allocation length.</summary>
    public static byte[] ReadToc(byte format, byte track, bool msf, ushort allocation)
    {
        var c = new byte[10];
        c[0] = 0x43;
        c[1] = (byte)(msf ? 0x02 : 0x00);
        c[2] = (byte)(format & 0x0F);
        c[6] = track;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>GET PERFORMANCE (ACh, 12 bytes), type 03h (write speed descriptors): bytes 8–9 = maximum number of
    /// descriptors, byte 10 = type.</summary>
    public static byte[] GetPerformanceWriteSpeed(ushort maxDescriptors)
    {
        var c = new byte[12];
        c[0] = 0xAC;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(8), maxDescriptors);
        c[10] = 0x03;
        return c;
    }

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

    /// <summary>MODE SENSE(10) (5Ah, 10 bytes), current values, DBD=1: byte 2 = PC|page code,
    /// bytes 7–8 = allocation length.</summary>
    public static byte[] ModeSense10(byte page, ushort allocation)
    {
        var c = new byte[10];
        c[0] = 0x5A;
        c[1] = 0x08;
        c[2] = (byte)(page & 0x3F);
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>MODE SELECT(10) (55h, 10 bytes), PF=1: bytes 7–8 = parameter list length.</summary>
    public static byte[] ModeSelect10(ushort parameterListLength)
    {
        var c = new byte[10];
        c[0] = 0x55;
        c[1] = 0x10;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), parameterListLength);
        return c;
    }

    /// <summary>SET CD SPEED (BBh, 12 bytes): bytes 2–3 = read speed, 4–5 = write speed, in kB/s
    /// (values ≥ FFFFh mean "maximum").</summary>
    public static byte[] SetCdSpeed(int readKBs, int writeKBs)
    {
        var c = new byte[12];
        c[0] = 0xBB;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(2), ClampSpeed(readKBs));
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(4), ClampSpeed(writeKBs));
        return c;
    }

    /// <summary>SEND OPC INFORMATION (54h, 10 bytes) with DoOpc=1 and no parameter list.</summary>
    public static byte[] SendOpcInformation() => [0x54, 0x01, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>PREVENT ALLOW MEDIUM REMOVAL (1Eh, 6 bytes): byte 4 bit 0 = Prevent.</summary>
    public static byte[] PreventAllowMediumRemoval(bool prevent) => [0x1E, 0, 0, 0, (byte)(prevent ? 1 : 0), 0];

    /// <summary>START STOP UNIT (1Bh, 6 bytes): byte 4 = LoEj|Start; eject = 02h, load = 03h.</summary>
    public static byte[] StartStopUnit(bool eject) => [0x1B, 0, 0, 0, (byte)(eject ? 0x02 : 0x03), 0];

    /// <summary>SEND CUE SHEET (5Dh, 10 bytes): bytes 6–8 = cue sheet size in bytes.</summary>
    public static byte[] SendCueSheet(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, 0xFFFFFF);
        var c = new byte[10];
        c[0] = 0x5D;
        c[6] = (byte)(length >> 16);
        c[7] = (byte)(length >> 8);
        c[8] = (byte)length;
        return c;
    }

    /// <summary>WRITE(10) (2Ah, 10 bytes): bytes 2–5 = LBA (signed), bytes 7–8 = transfer length in blocks.</summary>
    public static byte[] Write10(int lba, int sectors)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sectors);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sectors, 0xFFFF);
        var c = new byte[10];
        c[0] = 0x2A;
        BinaryPrimitives.WriteInt32BigEndian(c.AsSpan(2), lba);
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), (ushort)sectors);
        return c;
    }

    /// <summary>READ CD (BEh, 12 bytes): expected sector type any, bytes 2–5 = LBA, 6–8 = length; byte 9 = User Data
    /// (10h) plus C2 error bits (02h) when <paramref name="c2"/>; no sub-channel.</summary>
    public static byte[] ReadCd(int lba, int sectors, bool c2)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sectors);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sectors, 0xFFFFFF);
        var c = new byte[12];
        c[0] = 0xBE;
        BinaryPrimitives.WriteInt32BigEndian(c.AsSpan(2), lba);
        c[6] = (byte)(sectors >> 16);
        c[7] = (byte)(sectors >> 8);
        c[8] = (byte)sectors;
        c[9] = (byte)(0x10 | (c2 ? 0x02 : 0x00));
        return c;
    }

    /// <summary>READ CD MSF (B9h, 12 bytes): bytes 3–5 = starting MSF, 6–8 = ending MSF (exclusive), byte 9 as in
    /// <see cref="ReadCd"/>. Reads <paramref name="sectors"/> sectors from program-area <paramref name="lba"/>.</summary>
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

    /// <summary>READ BUFFER CAPACITY (5Ch, 10 bytes), Block=0: bytes 7–8 = allocation length.</summary>
    public static byte[] ReadBufferCapacity(ushort allocation = 12)
    {
        var c = new byte[10];
        c[0] = 0x5C;
        BinaryPrimitives.WriteUInt16BigEndian(c.AsSpan(7), allocation);
        return c;
    }

    /// <summary>SYNCHRONIZE CACHE(10) (35h, 10 bytes), Immed=0, whole medium.</summary>
    public static byte[] SynchronizeCache() => [0x35, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>BLANK (A1h, 12 bytes), Immed=0: byte 1 bits 0–2 = blanking type (1 = minimal).</summary>
    public static byte[] Blank(byte type) => [0xA1, (byte)(type & 0x07), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    private static ushort ClampSpeed(int kBs) => kBs is < 0 or >= 0xFFFF ? (ushort)0xFFFF : (ushort)kBs;
}
