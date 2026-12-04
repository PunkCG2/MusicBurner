using System.Globalization;
using MusicBurner.Core.Model;

namespace MusicBurner.Audio.Loudness;

/// <summary>
/// ReplayGain 2.0 gain selection: existing <c>REPLAYGAIN_*</c> tags win; otherwise the gain
/// brings the measured EBU R128 loudness to −18 LUFS. The result is always limited so that
/// <c>peak · 10^(gain/20) ≤ 1.0</c>.
/// </summary>
public static class ReplayGainCalculator
{
    /// <summary>ReplayGain 2.0 reference loudness.</summary>
    public const double TargetLufs = -18.0;

    /// <summary>
    /// Gain in dB to apply for <paramref name="mode"/>.
    /// </summary>
    /// <param name="mode">Off returns 0. Track uses the track tags; Album uses the album tags.</param>
    /// <param name="measuredLufs">
    /// Measured integrated loudness for the scope of <paramref name="mode"/> (track loudness, or
    /// album loudness from <see cref="R128Meter.AlbumLufs"/>). Used only when the matching gain
    /// tag is absent. Null or −∞ (silence) yields no gain.
    /// </param>
    /// <param name="measuredPeak">Measured sample peak (linear); used when the matching peak tag is absent.</param>
    /// <param name="trackGainTag">REPLAYGAIN_TRACK_GAIN in dB, if present.</param>
    /// <param name="trackPeakTag">REPLAYGAIN_TRACK_PEAK (linear), if present.</param>
    /// <param name="albumGainTag">REPLAYGAIN_ALBUM_GAIN in dB, if present.</param>
    /// <param name="albumPeakTag">REPLAYGAIN_ALBUM_PEAK (linear), if present.</param>
    public static double GainDb(
        ReplayGainMode mode,
        double? measuredLufs,
        double measuredPeak,
        double? trackGainTag = null,
        double? trackPeakTag = null,
        double? albumGainTag = null,
        double? albumPeakTag = null)
    {
        if (mode == ReplayGainMode.Off)
        {
            return 0.0;
        }

        var (gainTag, peakTag) = mode == ReplayGainMode.Album
            ? (albumGainTag, albumPeakTag)
            : (trackGainTag, trackPeakTag);

        double gain;
        if (gainTag is { } tagged && double.IsFinite(tagged))
        {
            gain = tagged;
        }
        else if (measuredLufs is { } lufs && double.IsFinite(lufs))
        {
            gain = TargetLufs - lufs;
        }
        else
        {
            return 0.0;
        }

        var peak = peakTag is { } p && double.IsFinite(p) && p >= 0 ? p : measuredPeak;
        return Math.Min(gain, PeakLimitDb(peak));
    }

    /// <summary>Largest gain (dB) that keeps <paramref name="peak"/> at or below full scale; +∞ for a zero peak.</summary>
    public static double PeakLimitDb(double peak) =>
        peak > 0 && double.IsFinite(peak) ? -20.0 * Math.Log10(peak) : double.PositiveInfinity;

    /// <summary>Parses a gain tag such as <c>"-6.54 dB"</c> (invariant culture, optional "dB" suffix).</summary>
    public static bool TryParseGainTag(string? text, out double gainDb)
    {
        gainDb = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (s.EndsWith("db", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^2].TrimEnd();
        }

        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
        {
            return false;
        }

        gainDb = v;
        return true;
    }

    /// <summary>Parses a peak tag such as <c>"0.988547"</c> (linear, non-negative, invariant culture).</summary>
    public static bool TryParsePeakTag(string? text, out double peak)
    {
        peak = 0;
        if (string.IsNullOrWhiteSpace(text)
            || !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            || !double.IsFinite(v)
            || v < 0)
        {
            return false;
        }

        peak = v;
        return true;
    }
}
