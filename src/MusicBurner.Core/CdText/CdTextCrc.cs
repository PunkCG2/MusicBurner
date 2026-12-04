namespace MusicBurner.Core.CdText;

/// <summary>
/// CRC of a CD-Text pack (MMC-3 Annex J): CRC-16 CCITT, polynomial x^16+x^12+x^5+1 (0x1021),
/// initial value 0, computed MSB-first over pack bytes 0..15, result inverted and stored
/// big-endian in bytes 16..17. Verified against the reference packs in libburn doc/cdtext.txt.
/// </summary>
public static class CdTextCrc
{
    private const ushort Polynomial = 0x1021;

    /// <summary>Computes the (already inverted) CRC of the first 16 bytes of a pack.</summary>
    public static ushort Compute(ReadOnlySpan<byte> header4AndPayload12)
    {
        if (header4AndPayload12.Length != 16)
        {
            throw new ArgumentException("A CD-Text pack CRC covers exactly 16 bytes.", nameof(header4AndPayload12));
        }

        ushort crc = 0;
        foreach (byte b in header4AndPayload12)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ Polynomial) : (ushort)(crc << 1);
            }
        }

        return (ushort)~crc;
    }

    /// <summary>Writes the CRC of <paramref name="pack"/> (18 bytes) into its bytes 16..17.</summary>
    public static void Apply(Span<byte> pack)
    {
        if (pack.Length != CdTextEncoder.PackSize)
        {
            throw new ArgumentException("A CD-Text pack is 18 bytes.", nameof(pack));
        }

        ushort crc = Compute(pack[..16]);
        pack[16] = (byte)(crc >> 8);
        pack[17] = (byte)crc;
    }

    /// <summary>True if the 18-byte <paramref name="pack"/> carries a correct CRC.</summary>
    public static bool IsValid(ReadOnlySpan<byte> pack)
    {
        if (pack.Length != CdTextEncoder.PackSize)
        {
            return false;
        }

        ushort crc = Compute(pack[..16]);
        return pack[16] == (byte)(crc >> 8) && pack[17] == (byte)crc;
    }
}
