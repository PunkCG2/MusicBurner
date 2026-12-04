namespace MusicBurner.Audio;

/// <summary>
/// Quantizes float samples (1.0 = full scale) to 16 bit with triangular (TPDF) dither of
/// ±1 LSB peak. The noise comes from <see cref="Random"/> with a fixed seed, so the same
/// input and seed always give the same output (spec §8.7).
/// </summary>
public sealed class TpdfDither
{
    private readonly Random _random;

    public TpdfDither(int seed) => _random = new Random(seed);

    /// <summary>Quantizes one sample, clamping to the 16-bit range.</summary>
    public short Quantize(float sample)
    {
        var v = sample * 32768.0 + (_random.NextDouble() - _random.NextDouble());
        var q = Math.Floor(v + 0.5);
        return q >= short.MaxValue ? short.MaxValue : q <= short.MinValue ? short.MinValue : (short)q;
    }
}
