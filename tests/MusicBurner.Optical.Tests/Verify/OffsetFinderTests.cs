using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Verify;

public class OffsetFinderTests
{
    private const int Rate = 44100;

    // Interleaved stereo: `silentSeconds` of silence, then `noiseSeconds` of deterministic noise.
    private static short[] Expected(int silentSeconds, int noiseSeconds)
    {
        var s = new short[(silentSeconds + noiseSeconds) * Rate * 2];
        var rnd = new Random(42);
        for (var i = silentSeconds * Rate * 2; i < s.Length; i++)
        {
            s[i] = (short)rnd.Next(short.MinValue, short.MaxValue + 1);
        }

        return s;
    }

    // read[k] = expected[k + offset] (stereo samples), zero outside.
    private static short[] Shift(short[] expected, int offset)
    {
        var r = new short[expected.Length];
        for (var k = 0; k < r.Length / 2; k++)
        {
            var src = k + offset;
            if (src >= 0 && src < expected.Length / 2)
            {
                r[2 * k] = expected[2 * src];
                r[2 * k + 1] = expected[2 * src + 1];
            }
        }

        return r;
    }

    [Fact]
    public void OffsetFinder_AnchorsOnFirstNonSilentBlock()
    {
        var expected = Expected(5, 2);
        var read = Shift(expected, 667);

        OffsetFinder.Find(expected, read, 2940).Should().Be(667);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    [InlineData(-2940)]
    [InlineData(2940)]
    public void OffsetFinder_FindsOffsetsWithinWindow(int offset)
    {
        var expected = Expected(1, 1);

        OffsetFinder.Find(expected, Shift(expected, offset), 2940).Should().Be(offset);
    }

    [Theory]
    [InlineData(667)]
    [InlineData(-667)]
    public void OffsetFinder_AudioFromFirstSample_Found(int offset)
    {
        var expected = Expected(0, 1);

        OffsetFinder.Find(expected, Shift(expected, offset), 2940).Should().Be(offset);
    }

    [Fact]
    public void OffsetFinder_OffsetOutsideWindow_ReturnsNull()
    {
        var expected = Expected(1, 1);

        OffsetFinder.Find(expected, Shift(expected, 2941), 2940).Should().BeNull();
    }

    [Fact]
    public void OffsetFinder_AllSilent_ReturnsNull()
    {
        var expected = new short[Rate * 2];

        OffsetFinder.Find(expected, expected, 2940).Should().BeNull();
    }

    [Fact]
    public void OffsetFinder_PureTone_NotAliasedToPeriodMultiple()
    {
        // 1 s silence, then a 441 Hz square-ish tone with a period of exactly 100 samples. Without the preceding
        // silence in the match, offset 667 would alias to 67 (667 − 6 periods).
        var expected = new short[2 * Rate * 2];
        for (var i = Rate; i < 2 * Rate; i++)
        {
            var v = (short)((i % 100) < 50 ? 8000 : -8000);
            expected[2 * i] = v;
            expected[2 * i + 1] = v;
        }

        OffsetFinder.Find(expected, Shift(expected, 667), 2940).Should().Be(667);
    }
}
