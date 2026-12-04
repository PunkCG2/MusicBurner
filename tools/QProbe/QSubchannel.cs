namespace QProbe;

/// <summary>Decoded Q sub-channel frame (Red Book mode-1 position data; BCD fields converted to binary).</summary>
/// <param name="Control">Control nibble (Q byte 0 bits 7-4).</param>
/// <param name="Adr">ADR nibble (Q byte 0 bits 3-0); 1 = position, 2 = MCN, 3 = ISRC.</param>
/// <param name="Track">TNO, binary; -1 when not valid BCD. 0xAA lead-out is reported as 0xAA.</param>
/// <param name="Index">INDEX, binary; -1 when not valid BCD.</param>
/// <param name="RelM">Relative minute (binary, -1 when invalid).</param>
/// <param name="RelS">Relative second.</param>
/// <param name="RelF">Relative frame.</param>
/// <param name="AbsM">Absolute minute.</param>
/// <param name="AbsS">Absolute second.</param>
/// <param name="AbsF">Absolute frame.</param>
/// <param name="BcdValid">True when every position field is valid BCD in range (sec &lt; 60, frame &lt; 75).</param>
/// <param name="StoredCrc">CRC as stored in Q bytes 10-11 (big-endian).</param>
/// <param name="ComputedCrc">Inverted CRC-16/CCITT over Q bytes 0-9.</param>
public sealed record QFrame(
    int Control,
    int Adr,
    int Track,
    int Index,
    int RelM,
    int RelS,
    int RelF,
    int AbsM,
    int AbsS,
    int AbsF,
    bool BcdValid,
    ushort StoredCrc,
    ushort ComputedCrc)
{
    /// <summary>True when the stored CRC matches the computed one.</summary>
    public bool CrcOk => StoredCrc == ComputedCrc;

    /// <summary>True when the stored CRC bytes are both zero (many drives zero it in formatted Q).</summary>
    public bool CrcZero => StoredCrc == 0;

    /// <summary>Absolute address in frames (M*4500 + S*75 + F), or -1 when not a valid position frame.</summary>
    public long AbsoluteFrames => Adr == 1 && BcdValid ? (AbsM * 4500L) + (AbsS * 75L) + AbsF : -1;

    /// <summary>True when this is a valid ADR-1 position frame whose absolute MSF equals <paramref name="lba"/> + 150.</summary>
    public bool MatchesLba(long lba) => AbsoluteFrames == lba + 150;

    /// <inheritdoc />
    public override string ToString() =>
        $"ctl={Control:X1} adr={Adr} tno={Fmt(Track)} idx={Fmt(Index)} rel={Fmt(RelM)}:{Fmt(RelS)}:{Fmt(RelF)} " +
        $"abs={Fmt(AbsM)}:{Fmt(AbsS)}:{Fmt(AbsF)} bcd={(BcdValid ? "ok" : "BAD")} " +
        $"crc stored={StoredCrc:X4} computed={ComputedCrc:X4} {(CrcOk ? "OK" : CrcZero ? "ZERO" : "MISMATCH")}";

    private static string Fmt(int v) => v < 0 ? "??" : v.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Q sub-channel helpers: CRC, BCD, decoding of formatted Q (READ CD sub-channel 010b) and of raw P-W (001b).</summary>
public static class QSubchannel
{
    /// <summary>Length of the formatted Q block returned by READ CD sub-channel 010b.</summary>
    public const int FormattedLength = 16;

    /// <summary>Length of the raw P-W block returned by READ CD sub-channel 001b.</summary>
    public const int RawLength = 96;

    /// <summary>CRC-16/CCITT (poly 1021h, init 0, no reflection) — the XMODEM variant, not inverted.</summary>
    public static ushort Crc16Ccitt(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    /// <summary>The Q-channel CRC as recorded on disc: inverted CRC-16/CCITT over the 10 Q data bytes.</summary>
    public static ushort QCrc(ReadOnlySpan<byte> q10) => (ushort)~Crc16Ccitt(q10[..10]);

    /// <summary>BCD byte to binary, or -1 when either nibble is above 9.</summary>
    public static int FromBcd(byte b)
    {
        int hi = b >> 4, lo = b & 0x0F;
        return hi > 9 || lo > 9 ? -1 : (hi * 10) + lo;
    }

    /// <summary>Binary 0-99 to BCD.</summary>
    public static byte ToBcd(int v) => (byte)(((v / 10) << 4) | (v % 10));

    /// <summary>Extracts the 12 Q bytes (10 data + 2 CRC) from 96 bytes of raw P-W: bit 6 of each byte, MSB first.</summary>
    public static byte[] ExtractQFromRaw(ReadOnlySpan<byte> raw96)
    {
        if (raw96.Length < RawLength)
        {
            throw new ArgumentException("Raw P-W block must be 96 bytes.", nameof(raw96));
        }

        var q = new byte[12];
        for (var i = 0; i < RawLength; i++)
        {
            if ((raw96[i] & 0x40) != 0)
            {
                q[i >> 3] |= (byte)(0x80 >> (i & 7));
            }
        }

        return q;
    }

    /// <summary>Decodes 12 Q bytes (bytes 0-9 data, 10-11 CRC). Formatted Q from READ CD has the same first 12 bytes.</summary>
    public static QFrame Decode(ReadOnlySpan<byte> q)
    {
        if (q.Length < 12)
        {
            throw new ArgumentException("Q block must be at least 12 bytes.", nameof(q));
        }

        var control = q[0] >> 4;
        var adr = q[0] & 0x0F;
        var tno = q[1] == 0xAA ? 0xAA : FromBcd(q[1]);
        var idx = FromBcd(q[2]);
        int rm = FromBcd(q[3]), rs = FromBcd(q[4]), rf = FromBcd(q[5]);
        int am = FromBcd(q[7]), asec = FromBcd(q[8]), af = FromBcd(q[9]);
        var bcd = tno >= 0 && idx >= 0 && rm >= 0 && rs is >= 0 and < 60 && rf is >= 0 and < 75
                  && am >= 0 && asec is >= 0 and < 60 && af is >= 0 and < 75;
        var stored = (ushort)((q[10] << 8) | q[11]);
        return new QFrame(control, adr, tno, idx, rm, rs, rf, am, asec, af, bcd, stored, QCrc(q[..10]));
    }

    /// <summary>Builds 12 Q bytes for an ADR-1 position frame with a valid CRC (used by tests).</summary>
    public static byte[] BuildPositionQ(int control, int track, int index, long relFrames, long absFrames)
    {
        var q = new byte[12];
        q[0] = (byte)((control << 4) | 1);
        q[1] = ToBcd(track);
        q[2] = ToBcd(index);
        q[3] = ToBcd((int)(relFrames / 4500));
        q[4] = ToBcd((int)(relFrames / 75 % 60));
        q[5] = ToBcd((int)(relFrames % 75));
        q[7] = ToBcd((int)(absFrames / 4500));
        q[8] = ToBcd((int)(absFrames / 75 % 60));
        q[9] = ToBcd((int)(absFrames % 75));
        var crc = QCrc(q.AsSpan(0, 10));
        q[10] = (byte)(crc >> 8);
        q[11] = (byte)crc;
        return q;
    }

    /// <summary>Spreads 12 Q bytes into the Q bit (bit 6) of 96 raw P-W bytes; other bits from <paramref name="fill"/>.</summary>
    public static byte[] BuildRaw(ReadOnlySpan<byte> q12, byte fill = 0x00)
    {
        var raw = new byte[RawLength];
        for (var i = 0; i < RawLength; i++)
        {
            var bit = (q12[i >> 3] & (0x80 >> (i & 7))) != 0;
            raw[i] = (byte)((fill & ~0x40) | (bit ? 0x40 : 0));
        }

        return raw;
    }

    /// <summary>True when every byte is zero (typical of an unwritten area returning success with no data).</summary>
    public static bool AllZero(ReadOnlySpan<byte> data) => data.IndexOfAnyExcept((byte)0) < 0;
}
