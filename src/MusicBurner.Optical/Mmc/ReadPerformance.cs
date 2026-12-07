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
