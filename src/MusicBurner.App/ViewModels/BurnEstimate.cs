namespace MusicBurner.App.ViewModels;

/// <summary>Rough burn + verify duration shown in the LCD (spec §6.4); not a promise, just guidance.</summary>
public static class BurnEstimate
{
    /// <summary>Fixed write overhead: OPC, lead-in with CD-Text, lead-out and closing.</summary>
    public static readonly TimeSpan WriteOverhead = TimeSpan.FromSeconds(30);

    /// <summary>Fixed verify overhead: reload, spin-up, TOC and CD-Text reads.</summary>
    public static readonly TimeSpan VerifyOverhead = TimeSpan.FromSeconds(20);

    /// <summary>Assumed audio read speed when verifying (×).</summary>
    public const int VerifyReadSpeedX = 24;

    /// <summary>Estimated time to burn <paramref name="usedSectors"/> at <paramref name="speedX"/>, plus verify if enabled.</summary>
    public static TimeSpan Compute(long usedSectors, int speedX, bool verify)
    {
        if (usedSectors <= 0 || speedX <= 0) return TimeSpan.Zero;
        var audio = usedSectors / (double)LcdViewModel.SectorsPerSecond;
        var total = TimeSpan.FromSeconds(audio / speedX) + WriteOverhead;
        if (verify) total += TimeSpan.FromSeconds(audio / VerifyReadSpeedX) + VerifyOverhead;
        return total;
    }
}
