using System.Text;
using QProbe;

namespace QProbe.Tests;

public class QSubchannelTests
{
    // Q frame for LBA 300 on track 1 (audio, control 0, ADR 1): rel 00:04:00, abs 00:06:00 (= 300 + 150 frames).
    // CRC computed independently (CRC-16/XMODEM over the 10 bytes, inverted) = 904Dh.
    private static readonly byte[] KnownQ = [0x01, 0x01, 0x01, 0x00, 0x04, 0x00, 0x00, 0x00, 0x06, 0x00, 0x90, 0x4D];

    [Fact]
    public void Crc16Ccitt_matches_standard_check_value()
    {
        QSubchannel.Crc16Ccitt(Encoding.ASCII.GetBytes("123456789")).Should().Be(0x31C3);
    }

    [Fact]
    public void QCrc_is_inverted_crc()
    {
        QSubchannel.QCrc(Encoding.ASCII.GetBytes("1234567890")).Should()
            .Be((ushort)~QSubchannel.Crc16Ccitt(Encoding.ASCII.GetBytes("1234567890")));
        QSubchannel.QCrc(KnownQ.AsSpan(0, 10)).Should().Be(0x904D);
    }

    [Fact]
    public void Decode_known_frame()
    {
        var f = QSubchannel.Decode(KnownQ);
        f.Control.Should().Be(0);
        f.Adr.Should().Be(1);
        f.Track.Should().Be(1);
        f.Index.Should().Be(1);
        (f.RelM, f.RelS, f.RelF).Should().Be((0, 4, 0));
        (f.AbsM, f.AbsS, f.AbsF).Should().Be((0, 6, 0));
        f.BcdValid.Should().BeTrue();
        f.CrcOk.Should().BeTrue();
        f.MatchesLba(300).Should().BeTrue();
        f.MatchesLba(301).Should().BeFalse();
    }

    [Fact]
    public void Decode_formatted_16_byte_block()
    {
        var block = new byte[16];
        KnownQ.CopyTo(block, 0);
        QSubchannel.Decode(block).MatchesLba(300).Should().BeTrue();
    }

    [Fact]
    public void Corrupted_frame_fails_crc()
    {
        var q = (byte[])KnownQ.Clone();
        q[9] ^= 0x01;
        QSubchannel.Decode(q).CrcOk.Should().BeFalse();
    }

    [Fact]
    public void Invalid_bcd_is_flagged()
    {
        var q = (byte[])KnownQ.Clone();
        q[8] = 0x6A;
        var f = QSubchannel.Decode(q);
        f.BcdValid.Should().BeFalse();
        f.AbsoluteFrames.Should().Be(-1);
    }

    [Fact]
    public void All_zero_frame_is_not_valid_position()
    {
        var f = QSubchannel.Decode(new byte[16]);
        f.Adr.Should().Be(0);
        f.MatchesLba(0).Should().BeFalse();
        f.CrcOk.Should().BeFalse();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(300L)]
    [InlineData(21329L)]
    [InlineData(141000L)]
    public void Built_frame_roundtrips_through_raw_pw(long lba)
    {
        var q = QSubchannel.BuildPositionQ(0, 1, 1, lba, lba + 150);
        var raw = QSubchannel.BuildRaw(q, fill: 0xBF);
        raw.Should().HaveCount(96);
        QSubchannel.ExtractQFromRaw(raw).Should().Equal(q);
        var f = QSubchannel.Decode(QSubchannel.ExtractQFromRaw(raw));
        f.CrcOk.Should().BeTrue();
        f.MatchesLba(lba).Should().BeTrue();
    }

    [Fact]
    public void Build_known_frame_matches_constant()
    {
        QSubchannel.BuildPositionQ(0, 1, 1, 300, 450).Should().Equal(KnownQ);
    }

    [Fact]
    public void Bcd_conversion()
    {
        QSubchannel.FromBcd(0x59).Should().Be(59);
        QSubchannel.FromBcd(0x5A).Should().Be(-1);
        QSubchannel.ToBcd(74).Should().Be(0x74);
    }
}
