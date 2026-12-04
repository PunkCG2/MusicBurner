namespace MusicBurner.Optical.Mmc;

/// <summary>CD minute/second/frame addressing (75 frames per second, LBA 0 = MSF 00:02:00).</summary>
public static class Msf
{
    /// <summary>Converts MSF to a signed LBA; minutes ≥ 90 address the lead-in (negative LBAs).</summary>
    public static long ToLba(int m, int s, int f) => ToLba(m, s, f, leadInWrap: true);

    /// <summary>Converts MSF to LBA; <paramref name="leadInWrap"/> = false for addresses that are never in the lead-in
    /// (e.g. the last possible lead-out start, which may exceed 89 minutes on oversized media).</summary>
    public static long ToLba(int m, int s, int f, bool leadInWrap)
    {
        long lba = ((m * 60L) + s) * 75 + f - 150;
        return leadInWrap && m >= 90 ? lba - 450_000 : lba;
    }

    /// <summary>Converts a program-area LBA (≥ −150) to absolute MSF.</summary>
    public static (byte M, byte S, byte F) FromLba(long lba)
    {
        var abs = lba + 150;
        if (abs < 0)
        {
            abs += 450_000;
        }

        return ((byte)(abs / (60 * 75)), (byte)(abs / 75 % 60), (byte)(abs % 75));
    }
}
