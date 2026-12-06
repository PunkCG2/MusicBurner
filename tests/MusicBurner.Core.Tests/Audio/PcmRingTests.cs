using MusicBurner.Core.Audio;

namespace MusicBurner.Core.Tests.Audio;

public class PcmRingTests
{
    /// <summary>Builds <paramref name="frames"/> stereo frames with increasing samples starting at <paramref name="start"/>.</summary>
    private static short[] Frames(int frames, int start = 1)
    {
        var s = new short[frames * 2];
        for (var i = 0; i < s.Length; i++)
        {
            s[i] = (short)(start + i);
        }
        return s;
    }

    [Fact]
    public void Write_then_read_roundtrip()
    {
        var ring = new PcmRing(8);
        var src = Frames(5);

        ring.Write(src).Should().Be(5);
        ring.AvailableFrames.Should().Be(5);
        ring.FreeFrames.Should().Be(3);

        var dest = new short[10];
        ring.Read(dest).Should().Be(5);

        dest.Should().Equal(src);
        ring.TotalReadFrames.Should().Be(5);
        ring.AvailableFrames.Should().Be(0);
        ring.FreeFrames.Should().Be(8);
    }

    [Fact]
    public void Wraps_around()
    {
        var ring = new PcmRing(8);
        var first = Frames(6, 1);
        var second = Frames(6, 100);
        var dest = new short[12];

        ring.Write(first).Should().Be(6);
        ring.Read(dest).Should().Be(6);
        ring.Write(second).Should().Be(6);
        ring.Read(dest).Should().Be(6);

        dest.Should().Equal(second);
        ring.TotalReadFrames.Should().Be(12);
    }

    [Fact]
    public void Write_returns_partial_when_full()
    {
        var ring = new PcmRing(8);

        ring.Write(Frames(10)).Should().Be(8);
        ring.FreeFrames.Should().Be(0);
        ring.AvailableFrames.Should().Be(8);
    }

    [Fact]
    public void Read_returns_partial_when_empty()
    {
        var ring = new PcmRing(8);
        var src = Frames(3);
        ring.Write(src);

        var dest = new short[16];
        ring.Read(dest).Should().Be(3);

        dest.AsSpan(0, 6).ToArray().Should().Equal(src);
        ring.TotalReadFrames.Should().Be(3);
    }

    [Fact]
    public void Clear_discards_pending_frames()
    {
        var ring = new PcmRing(8);
        ring.Write(Frames(5));

        ring.Clear();

        ring.AvailableFrames.Should().Be(0);
        ring.FreeFrames.Should().Be(8);
    }

    [Fact]
    public void Concurrent_producer_consumer_preserves_order()
    {
        const int total = 1_000_000;
        var ring = new PcmRing(4096);
        Exception? failure = null;

        var producer = new Thread(() =>
        {
            var chunk = new short[777 * 2];
            var next = 0;
            while (next < total)
            {
                var n = Math.Min(777, total - next);
                for (var i = 0; i < n; i++)
                {
                    chunk[i * 2] = (short)(next + i);
                    chunk[i * 2 + 1] = (short)~(next + i);
                }
                var offset = 0;
                while (offset < n)
                {
                    var w = ring.Write(chunk.AsSpan(offset * 2, (n - offset) * 2));
                    offset += w;
                    if (w == 0)
                    {
                        Thread.Yield();
                    }
                }
                next += n;
            }
        });

        var consumer = new Thread(() =>
        {
            var buf = new short[513 * 2];
            var expected = 0;
            while (expected < total)
            {
                var r = ring.Read(buf);
                if (r == 0)
                {
                    Thread.Yield();
                    continue;
                }
                for (var i = 0; i < r; i++)
                {
                    if (buf[i * 2] != (short)expected || buf[i * 2 + 1] != (short)~expected)
                    {
                        failure ??= new InvalidOperationException($"Mismatch at frame {expected}.");
                        return;
                    }
                    expected++;
                }
            }
        });

        producer.IsBackground = true;
        consumer.IsBackground = true;
        producer.Start();
        consumer.Start();
        producer.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();
        consumer.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();

        failure.Should().BeNull();
        ring.TotalReadFrames.Should().Be(total);
        ring.AvailableFrames.Should().Be(0);
    }
}
