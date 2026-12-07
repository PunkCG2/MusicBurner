using System.Buffers.Binary;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Read;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Read;

public class CdAudioReaderTests
{
    private const int Audio = CdAudioReader.AudioBytes;

    private static bool IsReadCd(byte[] c) => c[0] == 0xBE;

    private static int Lba(byte[] c) => BinaryPrimitives.ReadInt32BigEndian(c.AsSpan(2));

    private static int Count(byte[] c) => (c[6] << 16) | (c[7] << 8) | c[8];

    // Each sector's bytes are its LBA (low byte) + 1, so a zeroed sector is distinguishable.
    private static byte[] Sectors(int lba, int n)
    {
        var data = new byte[n * Audio];
        for (var s = 0; s < n; s++)
        {
            data.AsSpan(s * Audio, Audio).Fill((byte)(lba + s + 1));
        }

        return data;
    }

    private static CdAudioReader Reader(FakeTransport t, TimeProvider? time = null, string operation = "Verification") =>
        new(new MmcDevice(t), c2: false, time ?? TimeProvider.System, TimeSpan.FromMinutes(3), maxNoSense: 3, _ => { },
            operation);

    [Fact]
    public void Reads_chunk_bounded_by_transfer_limit()
    {
        var t = new FakeTransport { MaxTransferBytes = 65536 };
        t.On(IsReadCd, c => FakeResponse.Data(Sectors(Lba(c.Cdb), Count(c.Cdb))));
        var r = Reader(t);

        r.ChunkSectors.Should().Be(27);
        r.C2.Should().BeFalse();

        var audio = new byte[27 * Audio];
        var unreadable = new bool[27];
        r.Read(0, 27, wantC2: false, audio, default, unreadable, CancellationToken.None);

        t.CallsOf(0xBE).Should().ContainSingle();
        unreadable.Should().AllBeEquivalentTo(false);
        audio[26 * Audio].Should().Be(27);
    }

    [Fact]
    public void Unreadable_sector_is_zeroed_and_flagged()
    {
        var t = new FakeTransport();
        t.On(IsReadCd, c => Count(c.Cdb) > 1 || Lba(c.Cdb) == 102
            ? FakeResponse.Check(3, 0x11, 0x00)
            : FakeResponse.Data(Sectors(Lba(c.Cdb), 1)));
        var r = Reader(t);

        var audio = new byte[5 * Audio];
        audio.AsSpan().Fill(0xEE);
        var unreadable = new bool[5];
        r.Read(100, 5, wantC2: false, audio, default, unreadable, CancellationToken.None);

        unreadable.Should().Equal(false, false, true, false, false);
        audio.AsSpan(2 * Audio, Audio).ToArray().Should().AllBeEquivalentTo((byte)0);
        audio[0].Should().Be(101);
        audio[Audio].Should().Be(102);
        audio[3 * Audio].Should().Be(104);
        audio[4 * Audio].Should().Be(105);
    }

    [Fact]
    public void Lost_disc_throws_MediumLostException()
    {
        var t = new FakeTransport();
        t.On(IsReadCd, _ => FakeResponse.Check(2, 0x3A, 0x00));
        var r = Reader(t);

        var act = () => r.Read(0, 4, wantC2: false, new byte[4 * Audio], default, new bool[4], CancellationToken.None);

        act.Should().Throw<MediumLostException>();
    }

    [Fact]
    public void Stall_message_uses_operation()
    {
        var t = new FakeTransport();
        var time = new ManualTime();
        t.On(IsReadCd, _ =>
        {
            time.Advance(TimeSpan.FromSeconds(60));
            return FakeResponse.Check(3, 0x11, 0x00);
        });
        var r = Reader(t, time, operation: "Playback");

        var act = () => r.Read(0, 8, wantC2: false, new byte[8 * Audio], default, new bool[8], CancellationToken.None);

        act.Should().Throw<OpticalException>().Which.Message.Should().StartWith("Playback stalled");
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan d) => _ticks += d.Ticks;
    }
}
