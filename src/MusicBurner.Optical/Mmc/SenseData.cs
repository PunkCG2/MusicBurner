namespace MusicBurner.Optical.Mmc;

/// <summary>Parses SPC-4 sense data (fixed format 70h/71h and descriptor format 72h/73h).</summary>
public static class SenseData
{
    /// <summary>Extracts SK/ASC/ASCQ; returns a zero sense when the buffer is empty or unrecognised.</summary>
    public static MmcSense Parse(ReadOnlySpan<byte> s)
    {
        if (s.Length < 2)
        {
            return default;
        }

        var code = s[0] & 0x7F;
        if (code is 0x72 or 0x73)
        {
            return new MmcSense((byte)(s[1] & 0x0F), At(s, 2), At(s, 3));
        }

        if (code is 0x70 or 0x71 && s.Length >= 3)
        {
            return new MmcSense((byte)(s[2] & 0x0F), At(s, 12), At(s, 13));
        }

        return default;
    }

    private static byte At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : (byte)0;
}
