namespace MusicBurner.Audio.Loudness;

/// <summary>
/// EBU R128 integrated loudness meter for interleaved stereo float PCM, per ITU-R BS.1770-4:
/// K-weighting, 400 ms gating blocks with 75 % overlap (100 ms hop), absolute gate at −70 LUFS
/// and relative gate at −10 LU. Both channels have weight 1.0. Also tracks the sample peak.
/// Feed one track per instance; <see cref="AlbumLufs"/> pools the gating blocks of several.
/// </summary>
public sealed class R128Meter
{
    private const double AbsoluteGateLufs = -70.0;
    private const double RelativeGateLu = -10.0;
    private const int SubBlocksPerBlock = 4; // 400 ms block = 4 × 100 ms hops (75 % overlap).

    private readonly int _hopFrames;
    private Biquad _preL, _rlbL, _preR, _rlbR;

    // Energy (Σ yL² + yR²) of the 100 ms hop being filled, and of the last three completed hops.
    private double _hopEnergy;
    private int _hopFill;
    private readonly double[] _recentHops = new double[SubBlocksPerBlock - 1];
    private int _completedHops;

    // Mean square (summed over channels) of each completed 400 ms block.
    private readonly List<double> _blockPowers = [];

    public R128Meter(int sampleRate)
    {
        var (pre, rlb) = KWeighting.Coefficients(sampleRate);
        SampleRate = sampleRate;
        _hopFrames = (int)Math.Round(sampleRate / 10.0);
        _preL = new Biquad(pre);
        _preR = new Biquad(pre);
        _rlbL = new Biquad(rlb);
        _rlbR = new Biquad(rlb);
    }

    public int SampleRate { get; }

    /// <summary>Largest absolute sample value seen so far (linear, 1.0 = full scale).</summary>
    public double SamplePeak { get; private set; }

    /// <summary>Integrated loudness of everything added so far; −∞ when no block passes the gates.</summary>
    public double IntegratedLufs() => Gate(_blockPowers);

    /// <summary>Adds interleaved stereo samples (L, R, L, R…). Blocks may be any even length.</summary>
    public void Add(ReadOnlySpan<float> interleavedStereo)
    {
        if (interleavedStereo.Length % 2 != 0)
        {
            throw new ArgumentException("Interleaved stereo data must have an even sample count.", nameof(interleavedStereo));
        }

        var peak = SamplePeak;
        for (var i = 0; i < interleavedStereo.Length; i += 2)
        {
            double l = interleavedStereo[i];
            double r = interleavedStereo[i + 1];
            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));

            var yl = _rlbL.Process(_preL.Process(l));
            var yr = _rlbR.Process(_preR.Process(r));
            _hopEnergy += yl * yl + yr * yr;

            if (++_hopFill == _hopFrames)
            {
                CompleteHop();
            }
        }

        SamplePeak = peak;
    }

    /// <summary>Integrated loudness of a whole stream given as interleaved stereo blocks.</summary>
    public static double IntegratedLufs(IEnumerable<float[]> interleavedStereoBlocks, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(interleavedStereoBlocks);
        var meter = new R128Meter(sampleRate);
        foreach (var block in interleavedStereoBlocks)
        {
            meter.Add(block);
        }

        return meter.IntegratedLufs();
    }

    /// <summary>
    /// Album loudness (ReplayGain 2.0): the gating is applied to the pooled 400 ms blocks of
    /// every track, as if the album were one programme.
    /// </summary>
    public static double AlbumLufs(IEnumerable<R128Meter> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return Gate(tracks.SelectMany(t => t._blockPowers).ToList());
    }

    private void CompleteHop()
    {
        var hop = _hopEnergy;
        _hopEnergy = 0;
        _hopFill = 0;
        _completedHops++;

        if (_completedHops >= SubBlocksPerBlock)
        {
            var energy = hop;
            foreach (var e in _recentHops)
            {
                energy += e;
            }

            _blockPowers.Add(energy / (SubBlocksPerBlock * (double)_hopFrames));
        }

        // Shift the window of the last three hops.
        for (var i = 0; i < _recentHops.Length - 1; i++)
        {
            _recentHops[i] = _recentHops[i + 1];
        }

        _recentHops[^1] = hop;
    }

    private static double Loudness(double power) => -0.691 + 10.0 * Math.Log10(power);

    private static double Gate(IReadOnlyList<double> blockPowers)
    {
        double sum = 0;
        var count = 0;
        foreach (var p in blockPowers)
        {
            if (Loudness(p) > AbsoluteGateLufs)
            {
                sum += p;
                count++;
            }
        }

        if (count == 0)
        {
            return double.NegativeInfinity;
        }

        var relativeGate = Loudness(sum / count) + RelativeGateLu;

        sum = 0;
        count = 0;
        foreach (var p in blockPowers)
        {
            var l = Loudness(p);
            if (l > AbsoluteGateLufs && l > relativeGate)
            {
                sum += p;
                count++;
            }
        }

        return count == 0 ? double.NegativeInfinity : Loudness(sum / count);
    }
}
