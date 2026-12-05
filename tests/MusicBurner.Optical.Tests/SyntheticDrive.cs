using System.Buffers.Binary;

namespace MusicBurner.Optical.Tests;

/// <summary>
/// Synthetic MMC responses shaped per MMC-6, standing in for the real-drive fixtures (tests/fixtures/gu90n) until they
/// exist. Each builder documents the section it follows.
/// </summary>
public static class SyntheticDrive
{
    /// <summary>ATIP lead-in start of the synthetic blank CD-R: 97:26:66 = LBA −11634.</summary>
    public static readonly (byte M, byte S, byte F) LeadInMsf = (97, 26, 66);

    /// <summary>Last possible lead-out start of the synthetic blank CD-R: 79:59:74 = LBA 359 849.</summary>
    public static readonly (byte M, byte S, byte F) LeadOutMsf = (79, 59, 74);

    /// <summary>LBA of <see cref="LeadInMsf"/>.</summary>
    public const long LeadInLba = -11634;

    /// <summary>LBA of <see cref="LeadOutMsf"/>.</summary>
    public const long LeadOutLba = 359849;

    /// <summary>
    /// GET CONFIGURATION response (MMC-6 §6.6.2): 8-byte feature header (bytes 6–7 = current profile) followed by the
    /// CD Mastering feature 002Eh descriptor (MMC-6 §5.3.25): byte 4 = BUF(6) SAO(5) RawMS(4) Raw(3) TestWrite(2)
    /// CD-RW(1) R-W(0); bytes 5–7 = maximum cue sheet length.
    /// </summary>
    public static byte[] Configuration(ushort profile, byte masteringFlags = 0x6F)
    {
        byte[] feature = [0x00, 0x2E, 0x01, 0x04, masteringFlags, 0x00, 0x10, 0x00];
        var r = new byte[8 + feature.Length];
        BinaryPrimitives.WriteUInt32BigEndian(r, (uint)(r.Length - 4));
        BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(6), profile);
        feature.CopyTo(r, 8);
        return r;
    }

    /// <summary>
    /// READ DISC INFORMATION, standard disc information (MMC-6 §6.22.3.1): byte 2 bits 0–1 = disc status
    /// (0 empty, 1 incomplete, 2 complete), bit 4 = erasable; bytes 16–19 = last session lead-in start (CD: MSF in
    /// bytes 17–19); bytes 20–23 = last possible lead-out start (CD: MSF in bytes 21–23).
    /// </summary>
    public static byte[] DiscInformation(byte status = 0, bool erasable = false)
    {
        var r = new byte[34];
        BinaryPrimitives.WriteUInt16BigEndian(r, 32);
        r[2] = (byte)(status | (erasable ? 0x10 : 0));
        r[3] = 1;
        r[4] = 1;
        r[5] = 1;
        r[6] = 1;
        r[17] = LeadInMsf.M;
        r[18] = LeadInMsf.S;
        r[19] = LeadInMsf.F;
        r[21] = LeadOutMsf.M;
        r[22] = LeadOutMsf.S;
        r[23] = LeadOutMsf.F;
        return r;
    }

    /// <summary>
    /// READ TOC/PMA/ATIP format 0100b, ATIP (MMC-6 §6.26.3.6): 4-byte header, byte 6 bit 6 = disc type (CD-RW),
    /// bytes 8–10 = ATIP start time of lead-in (M, S, F), bytes 12–14 = last possible start of lead-out (M, S, F).
    /// </summary>
    public static byte[] Atip(bool rewritable = false)
    {
        var r = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(r, 26);
        r[4] = 0x55;
        r[6] = (byte)(rewritable ? 0x40 : 0x00);
        r[8] = LeadInMsf.M;
        r[9] = LeadInMsf.S;
        r[10] = LeadInMsf.F;
        r[12] = LeadOutMsf.M;
        r[13] = LeadOutMsf.S;
        r[14] = LeadOutMsf.F;
        return r;
    }

    /// <summary>
    /// READ TOC/PMA/ATIP format 0000b, formatted TOC with LBA addresses (MMC-6 §6.26.3.2): 4-byte header (data
    /// length, first and last track), then 8-byte descriptors (byte 1 = ADR/control, byte 2 = track number, bytes 4–7 =
    /// start LBA) ending with the lead-out (track AAh). Two tracks; control 4 (data) when <paramref name="data"/>.
    /// </summary>
    public static byte[] Toc(int leadOutLba, bool data = false)
    {
        var control = (byte)(0x10 | (data ? 0x04 : 0x00));
        var r = new byte[4 + 3 * 8];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        r[2] = 1;
        r[3] = 2;
        (byte Track, int Lba)[] entries = [(1, 0), (2, leadOutLba / 2), (0xAA, leadOutLba)];
        for (var i = 0; i < entries.Length; i++)
        {
            var d = r.AsSpan(4 + 8 * i);
            d[1] = control;
            d[2] = entries[i].Track;
            BinaryPrimitives.WriteInt32BigEndian(d[4..], entries[i].Lba);
        }

        return r;
    }

    /// <summary>
    /// GET PERFORMANCE type 03h, Write Speed descriptors (MMC-6 §6.8.2.6): 8-byte header (bytes 0–3 data length),
    /// then 16-byte descriptors with End LBA at 4–7, Read Speed at 8–11 and Write Speed at 12–15 (kB/s).
    /// </summary>
    public static byte[] WriteSpeeds(params int[] kBps)
    {
        var r = new byte[8 + 16 * kBps.Length];
        BinaryPrimitives.WriteUInt32BigEndian(r, (uint)(r.Length - 4));
        for (var i = 0; i < kBps.Length; i++)
        {
            var d = r.AsSpan(8 + 16 * i);
            BinaryPrimitives.WriteUInt32BigEndian(d[4..], (uint)LeadOutLba);
            BinaryPrimitives.WriteUInt32BigEndian(d[8..], 7056);
            BinaryPrimitives.WriteUInt32BigEndian(d[12..], (uint)kBps[i]);
        }

        return r;
    }

    /// <summary>
    /// MODE SENSE(10) response with no block descriptors (SPC-4 §7.5.5) carrying a Write Parameters page 05h
    /// (MMC-6 §7.5.4) of page length 32h, pre-filled with TAO defaults as many drives report it.
    /// </summary>
    public static byte[] ModeSenseWriteParameters()
    {
        var page = new byte[2 + 0x32];
        page[0] = 0x85; // PS=1, page 05h
        page[1] = 0x32;
        page[2] = 0x21; // LS_V | TAO
        page[3] = 0x04; // track mode 4
        page[4] = 0x08; // data block type 8 (mode 1)
        page[5] = 0x00;
        page[8] = 0x00;
        BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(14), 150);
        var r = new byte[8 + page.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        page.CopyTo(r, 8);
        return r;
    }

    /// <summary>
    /// MODE SENSE(10) response wrapping <paramref name="page"/> (page code byte onward) with an 8-byte header and no
    /// block descriptors; PS is set as a drive reports it.
    /// </summary>
    public static byte[] ModeSenseResponse(ReadOnlySpan<byte> page)
    {
        var r = new byte[8 + page.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        page.CopyTo(r.AsSpan(8));
        r[8] |= 0x80;
        return r;
    }

    /// <summary>
    /// MODE SENSE(10) response carrying the CD/DVD Capabilities page 2Ah (MMC-6 §7.4, legacy layout) with the current
    /// write speed selected (kB/s) at bytes 28–29 and no write speed descriptors (bytes 30–31 = 0).
    /// </summary>
    public static byte[] ModeSenseCapabilities(ushort currentWriteKBs)
    {
        var page = new byte[2 + 0x1E];
        page[0] = 0x2A;
        page[1] = 0x1E;
        BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(28), currentWriteKBs);
        return ModeSenseResponse(page);
    }

    /// <summary>READ BUFFER CAPACITY response (MMC-6 §6.23): bytes 4–7 buffer length, 8–11 blank length.</summary>
    public static byte[] BufferCapacity(uint length, uint blank)
    {
        var r = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(r, 10);
        BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(4), length);
        BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(8), blank);
        return r;
    }

    /// <summary>A drive with a blank CD-R (profile 0009h) answering every query used by media detection and SAO.</summary>
    public static FakeTransport BlankCdr()
    {
        var t = new FakeTransport();
        t.On(0x46, Configuration(0x0009));
        t.On(0x51, DiscInformation());
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 4, _ => FakeResponse.Data(Atip()));
        t.On(0xAC, WriteSpeeds(4234, 2821, 1764));
        // Page 05h reads back what was last selected, as a drive that honours MODE SELECT does.
        byte[]? selected = null;
        t.On(c => c[0] == 0x55, call =>
        {
            selected = call.DataOut.AsSpan(8).ToArray();
            return FakeResponse.Ok;
        });
        t.On(c => c[0] == 0x5A && (c[2] & 0x3F) == 0x05, _ => FakeResponse.Data(
            selected is null ? ModeSenseWriteParameters() : ModeSenseResponse(selected)));
        t.On(c => c[0] == 0x5A && (c[2] & 0x3F) == 0x2A, _ => FakeResponse.Data(ModeSenseCapabilities(4234)));
        t.On(0x5C, BufferCapacity(2 * 1024 * 1024, 2 * 1024 * 1024));
        return t;
    }
}
