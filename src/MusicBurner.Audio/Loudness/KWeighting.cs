namespace MusicBurner.Audio.Loudness;

/// <summary>Normalised biquad coefficients (a0 = 1): y = b0·x + b1·x₋₁ + b2·x₋₂ − a1·y₋₁ − a2·y₋₂.</summary>
public readonly record struct BiquadCoefficients(double B0, double B1, double B2, double A1, double A2);

/// <summary>
/// ITU-R BS.1770-4 K-weighting: a high-shelf "pre-filter" (head effects) followed by the
/// RLB high-pass. BS.1770 only tabulates the 48 kHz coefficients; for other rates they are
/// recomputed from the analogue prototype with the bilinear transform (same parameters as
/// libebur128), which reproduces the 48 kHz table to ~1e-12.
/// </summary>
public static class KWeighting
{
    // Pre-filter (high shelf) analogue prototype.
    private const double ShelfF0 = 1681.974450955533;
    private const double ShelfGainDb = 3.999843853973347;
    private const double ShelfQ = 0.7071752369554196;

    // RLB (high-pass) analogue prototype.
    private const double HighPassF0 = 38.13547087602444;
    private const double HighPassQ = 0.5003270373238773;

    /// <summary>Coefficients of both K-weighting stages for <paramref name="sampleRate"/>.</summary>
    public static (BiquadCoefficients PreFilter, BiquadCoefficients Rlb) Coefficients(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);

        var k = Math.Tan(Math.PI * ShelfF0 / sampleRate);
        var vh = Math.Pow(10.0, ShelfGainDb / 20.0);
        var vb = Math.Pow(vh, 0.4996667741545416);
        var a0 = 1.0 + k / ShelfQ + k * k;
        var pre = new BiquadCoefficients(
            B0: (vh + vb * k / ShelfQ + k * k) / a0,
            B1: 2.0 * (k * k - vh) / a0,
            B2: (vh - vb * k / ShelfQ + k * k) / a0,
            A1: 2.0 * (k * k - 1.0) / a0,
            A2: (1.0 - k / ShelfQ + k * k) / a0);

        k = Math.Tan(Math.PI * HighPassF0 / sampleRate);
        a0 = 1.0 + k / HighPassQ + k * k;
        var rlb = new BiquadCoefficients(
            B0: 1.0,
            B1: -2.0,
            B2: 1.0,
            A1: 2.0 * (k * k - 1.0) / a0,
            A2: (1.0 - k / HighPassQ + k * k) / a0);

        return (pre, rlb);
    }
}

/// <summary>Transposed direct form II biquad state for one channel.</summary>
internal struct Biquad
{
    private readonly BiquadCoefficients _c;
    private double _z1;
    private double _z2;

    public Biquad(BiquadCoefficients c)
    {
        _c = c;
        _z1 = 0;
        _z2 = 0;
    }

    public double Process(double x)
    {
        var y = _c.B0 * x + _z1;
        _z1 = _c.B1 * x - _c.A1 * y + _z2;
        _z2 = _c.B2 * x - _c.A2 * y;
        return y;
    }
}
