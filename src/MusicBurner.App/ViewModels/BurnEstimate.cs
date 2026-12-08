namespace MusicBurner.App.ViewModels;

/// <summary>
/// Rough burn + verify duration shown in the LCD (spec §6.2, §6.4): <c>sectors / (X · 75)</c> plus 30 s of lead-in and
/// lead-out, plus, with verification, reading the disc back at the maximum read speed. Guidance, not a promise.
/// </summary>
public static class BurnEstimate
{
    /// <summary>Fixed write overhead: lead-in (with CD-Text) and lead-out.</summary>
    public static readonly TimeSpan WriteOverhead = TimeSpan.FromSeconds(30);

    /// <summary>Read speed assumed for verification when the drive reports none (×).</summary>
    public const int VerifyReadSpeedX = 24;

    /// <summary>Approximate share of the audio a quick (sampling) verification reads: at least 25 % of each track.</summary>
    public const double QuickVerifyFraction = 0.25;

    /// <summary>Estimated time to burn <paramref name="usedSectors"/> at <paramref name="speedX"/>, plus verify if enabled.</summary>
    /// <param name="usedSectors">Program sectors.</param>
    /// <param name="speedX">Write speed (×).</param>
    /// <param name="verify">Add the verification read.</param>
    /// <param name="readSpeedX">Maximum read speed (×); 0 or less uses <see cref="VerifyReadSpeedX"/>.</param>
    /// <param name="verifyFraction">Share of the disc the verification reads (1 = full; quick verification ≈ <see cref="QuickVerifyFraction"/>).</param>
    public static TimeSpan Compute(long usedSectors, int speedX, bool verify, int readSpeedX = VerifyReadSpeedX, double verifyFraction = 1.0)
    {
        if (usedSectors <= 0 || speedX <= 0) return TimeSpan.Zero;
        var total = TimeSpan.FromSeconds(usedSectors / (speedX * (double)LcdViewModel.SectorsPerSecond)) + WriteOverhead;
        if (verify)
        {
            var read = readSpeedX > 0 ? readSpeedX : VerifyReadSpeedX;
            total += TimeSpan.FromSeconds(usedSectors * Math.Clamp(verifyFraction, 0, 1) / (read * (double)LcdViewModel.SectorsPerSecond));
        }

        return total;
    }
}
