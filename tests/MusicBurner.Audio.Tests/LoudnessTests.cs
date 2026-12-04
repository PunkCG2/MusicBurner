using MusicBurner.Audio.Loudness;
using MusicBurner.Core.Model;

namespace MusicBurner.Audio.Tests;

/// <summary>
/// ITU-R BS.1770-4 / EBU R128 meter and ReplayGain 2.0 calculator.
/// Expected loudness values come from EBU Tech 3341 (minimum requirements test signals,
/// cases 1–5); every signal is synthesised here, no fixture files.
/// </summary>
public class LoudnessTests
{
    private const double Tolerance = 0.1; // EBU Tech 3341: ±0.1 LU for integrated loudness.

    // ---------- K-weighting filter ----------

    [Fact]
    public void KWeighting_At48kHz_MatchesBs1770Tables()
    {
        var (pre, rlb) = KWeighting.Coefficients(48000);

        // BS.1770-4, Table 1 (pre-filter) and Table 2 (RLB filter).
        pre.B0.Should().BeApproximately(1.53512485958697, 1e-9);
        pre.B1.Should().BeApproximately(-2.69169618940638, 1e-9);
        pre.B2.Should().BeApproximately(1.19839281085285, 1e-9);
        pre.A1.Should().BeApproximately(-1.69065929318241, 1e-9);
        pre.A2.Should().BeApproximately(0.73248077421585, 1e-9);

        rlb.B0.Should().Be(1.0);
        rlb.B1.Should().Be(-2.0);
        rlb.B2.Should().Be(1.0);
        rlb.A1.Should().BeApproximately(-1.99004745483398, 1e-9);
        rlb.A2.Should().BeApproximately(0.99007225036621, 1e-9);
    }

    // ---------- Integrated loudness: EBU Tech 3341 ----------

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void R128_Tech3341_Case1_Sine1kHz_Minus23dBFS_Is_Minus23LUFS(int rate)
    {
        var lufs = R128Meter.IntegratedLufs(Signal(rate, (20, -23.0)), rate);
        lufs.Should().BeApproximately(-23.0, Tolerance);
    }

    // The task brief names this test with an expectation of −23 LUFS, but a stereo 1 kHz sine at
    // −20 dBFS measures −20 LUFS under BS.1770-4 (Tech 3341 case 1 is the −23 dBFS sine above).
    [Fact]
    public void R128_Sine1kHz_Minus20dBFS_Approximately_Minus20LUFS()
    {
        var lufs = R128Meter.IntegratedLufs(Signal(48000, (20, -20.0)), 48000);
        lufs.Should().BeApproximately(-20.0, Tolerance);
    }

    [Fact]
    public void R128_Tech3341_Case2_Sine1kHz_Minus33dBFS_Is_Minus33LUFS()
    {
        var lufs = R128Meter.IntegratedLufs(Signal(48000, (20, -33.0)), 48000);
        lufs.Should().BeApproximately(-33.0, Tolerance);
    }

    [Fact]
    public void R128_Tech3341_Case3_RelativeGate()
    {
        var lufs = R128Meter.IntegratedLufs(
            Signal(48000, (10, -36.0), (60, -23.0), (10, -36.0)), 48000);
        lufs.Should().BeApproximately(-23.0, Tolerance);
    }

    [Fact]
    public void R128_Tech3341_Case4_AbsoluteAndRelativeGate()
    {
        var lufs = R128Meter.IntegratedLufs(
            Signal(48000, (10, -72.0), (10, -36.0), (60, -23.0), (10, -36.0), (10, -72.0)), 48000);
        lufs.Should().BeApproximately(-23.0, Tolerance);
    }

    [Fact]
    public void R128_Tech3341_Case5_LoudSectionsAveraged()
    {
        var lufs = R128Meter.IntegratedLufs(
            Signal(48000, (20, -26.0), (20.1, -20.0), (20, -26.0)), 48000);
        lufs.Should().BeApproximately(-23.0, Tolerance);
    }

    [Fact]
    public void R128_Silence_IsNegativeInfinity()
    {
        var lufs = R128Meter.IntegratedLufs(Signal(44100, (5, double.NegativeInfinity)), 44100);
        lufs.Should().Be(double.NegativeInfinity);
    }

    [Fact]
    public void R128_ShorterThanOneBlock_IsNegativeInfinity()
    {
        var lufs = R128Meter.IntegratedLufs(Signal(44100, (0.3, -23.0)), 44100);
        lufs.Should().Be(double.NegativeInfinity);
    }

    [Fact]
    public void R128_ResultDoesNotDependOnInputChunking()
    {
        var whole = Signal(44100, (5, -18.0)).SelectMany(b => b).ToArray();
        var oneChunk = R128Meter.IntegratedLufs([whole], 44100);
        var oddChunks = R128Meter.IntegratedLufs(whole.Chunk(2 * 777).Select(c => c.ToArray()), 44100);

        oddChunks.Should().Be(oneChunk);
    }

    [Fact]
    public void R128_OddLengthInterleavedBlock_Throws()
    {
        var meter = new R128Meter(44100);
        var act = () => meter.Add(new float[3]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void R128_TracksSamplePeak()
    {
        var meter = new R128Meter(44100);
        meter.Add([0.1f, -0.5f, 0.25f, 0.2f]);
        meter.SamplePeak.Should().BeApproximately(0.5, 1e-9);
    }

    [Fact]
    public void R128_AlbumLoudness_PoolsGatingBlocksOfAllTracks()
    {
        var loud = new R128Meter(48000);
        foreach (var b in Signal(48000, (10, -20.0))) loud.Add(b);
        var quiet = new R128Meter(48000);
        foreach (var b in Signal(48000, (10, -26.0))) quiet.Add(b);

        // Equal durations, both above the relative gate (−20 vs −26 → gate at ≈ −32.0):
        // mean power of 10^(-2.0) and 10^(-2.6) → ≈ −22.03 LUFS.
        var expected = 10 * Math.Log10((Math.Pow(10, -2.0) + Math.Pow(10, -2.6)) / 2);
        R128Meter.AlbumLufs([loud, quiet]).Should().BeApproximately(expected, Tolerance);
    }

    // ---------- ReplayGain ----------

    [Fact]
    public void Gain_TargetsMinus18Lufs()
    {
        ReplayGainCalculator.GainDb(ReplayGainMode.Track, measuredLufs: -23.0, measuredPeak: 0.1)
            .Should().BeApproximately(5.0, 1e-9);
    }

    [Fact]
    public void Gain_LimitedByPeak()
    {
        // −30 LUFS wants +12 dB, but a 0.5 peak only allows 20·log10(1/0.5) ≈ +6.02 dB.
        var gain = ReplayGainCalculator.GainDb(ReplayGainMode.Track, measuredLufs: -30.0, measuredPeak: 0.5);

        gain.Should().BeApproximately(-20 * Math.Log10(0.5), 1e-9);
        (0.5 * Math.Pow(10, gain / 20)).Should().BeLessThanOrEqualTo(1.0 + 1e-12);
    }

    [Fact]
    public void Gain_UsesExistingTags()
    {
        // Tags win over the measurement; tag peak drives the limiter.
        ReplayGainCalculator.GainDb(ReplayGainMode.Track, measuredLufs: -23.0, measuredPeak: 0.1,
                trackGainTag: -3.5, trackPeakTag: 0.9)
            .Should().BeApproximately(-3.5, 1e-9);

        ReplayGainCalculator.GainDb(ReplayGainMode.Track, measuredLufs: null, measuredPeak: 0.1,
                trackGainTag: 9.0, trackPeakTag: 0.5)
            .Should().BeApproximately(-20 * Math.Log10(0.5), 1e-9);
    }

    [Fact]
    public void Gain_AlbumMode_UsesAlbumTags_AndFallsBackToMeasurement()
    {
        ReplayGainCalculator.GainDb(ReplayGainMode.Album, measuredLufs: -20.0, measuredPeak: 0.1,
                trackGainTag: -1.0, trackPeakTag: 0.2, albumGainTag: -2.5, albumPeakTag: 0.3)
            .Should().BeApproximately(-2.5, 1e-9);

        // Only track tags present: album mode ignores them and uses the (album) measurement.
        ReplayGainCalculator.GainDb(ReplayGainMode.Album, measuredLufs: -20.0, measuredPeak: 0.1,
                trackGainTag: -1.0, trackPeakTag: 0.2)
            .Should().BeApproximately(2.0, 1e-9);
    }

    [Fact]
    public void Gain_Off_IsZero()
    {
        ReplayGainCalculator.GainDb(ReplayGainMode.Off, measuredLufs: -40.0, measuredPeak: 0.01,
                trackGainTag: 7.0)
            .Should().Be(0.0);
    }

    [Fact]
    public void Gain_SilenceOrMissingLoudness_IsZero()
    {
        ReplayGainCalculator.GainDb(ReplayGainMode.Track, double.NegativeInfinity, 0.0).Should().Be(0.0);
        ReplayGainCalculator.GainDb(ReplayGainMode.Track, null, 0.5).Should().Be(0.0);
    }

    [Theory]
    [InlineData("-6.54 dB", -6.54)]
    [InlineData("+2.10 dB", 2.10)]
    [InlineData("  1.5db ", 1.5)]
    [InlineData("-0.25", -0.25)]
    public void Tags_ParseGain(string text, double expected)
    {
        ReplayGainCalculator.TryParseGainTag(text, out var gain).Should().BeTrue();
        gain.Should().BeApproximately(expected, 1e-9);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("loud")]
    [InlineData("-6,54 dB")]
    [InlineData("NaN")]
    public void Tags_RejectInvalidGain(string? text)
    {
        ReplayGainCalculator.TryParseGainTag(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("0.988547", 0.988547, true)]
    [InlineData("1.2", 1.2, true)]
    [InlineData("-0.5", 0, false)]
    [InlineData("x", 0, false)]
    public void Tags_ParsePeak(string text, double expected, bool ok)
    {
        ReplayGainCalculator.TryParsePeakTag(text, out var peak).Should().Be(ok);
        if (ok) peak.Should().BeApproximately(expected, 1e-9);
    }

    // ---------- Signal generation ----------

    /// <summary>
    /// Stereo (identical channels) 1 kHz sine, phase-continuous across segments, each segment
    /// given as (seconds, peak level in dBFS). Yielded in 4096-frame interleaved blocks.
    /// </summary>
    private static IEnumerable<float[]> Signal(int rate, params (double Seconds, double Dbfs)[] segments)
    {
        const int framesPerBlock = 4096;
        var buffer = new List<float>(2 * framesPerBlock);
        long n = 0;
        foreach (var (seconds, dbfs) in segments)
        {
            var amp = Math.Pow(10, dbfs / 20);
            var frames = (long)Math.Round(seconds * rate);
            for (long i = 0; i < frames; i++, n++)
            {
                var s = (float)(amp * Math.Sin(2 * Math.PI * 1000.0 * n / rate));
                buffer.Add(s);
                buffer.Add(s);
                if (buffer.Count == 2 * framesPerBlock)
                {
                    yield return buffer.ToArray();
                    buffer.Clear();
                }
            }
        }

        if (buffer.Count > 0) yield return buffer.ToArray();
    }
}
