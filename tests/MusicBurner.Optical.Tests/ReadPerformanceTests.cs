using System.Buffers.Binary;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

public class ReadPerformanceTests
{
    [Fact]
    public void CdCapabilities_ParsesSpeedsAndFlags()
    {
        var p = Page2A(maxRead: 4234, curRead: 1411, curWriteSelected: 4234, writeSpeeds: [4234, 2822]);

        var c = CdCapabilities.Parse(p);

        c.CdDaSupported.Should().BeTrue();
        c.CdDaAccurate.Should().BeTrue();
        c.C2PointersSupported.Should().BeTrue();
        c.MaxReadKBs.Should().Be(4234);
        c.CurrentReadKBs.Should().Be(1411);
        c.BufferKB.Should().Be(2048);
        c.MaxWriteKBs.Should().Be(4234);
        c.CurrentWriteKBs.Should().Be(4234);
        c.RotationControl.Should().Be(1);
        c.WriteSpeeds.Should().Equal(4234, 2822);
    }

    [Fact]
    public void CdCapabilities_ShortPageLeavesLaterFieldsEmpty_AndRejectsOtherPages()
    {
        var p = Page2A(maxRead: 7056, curRead: 7056, curWriteSelected: 0, writeSpeeds: [])[..20];

        var c = CdCapabilities.Parse(p);
        c.MaxReadKBs.Should().Be(7056);
        c.MaxWriteKBs.Should().Be(4234);
        c.CurrentWriteKBs.Should().Be(0);
        c.RotationControl.Should().Be(-1);
        c.WriteSpeeds.Should().BeEmpty();

        var act = () => CdCapabilities.Parse(new byte[] { 0x05, 0x32, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MmcDevice_ReadCdCapabilities_ParsesModeSensePage()
    {
        var page = Page2A(maxRead: 4234, curRead: 705, curWriteSelected: 0, writeSpeeds: []);
        var reply = new byte[8 + page.Length];
        BinaryPrimitives.WriteUInt16BigEndian(reply, (ushort)(reply.Length - 2));
        page.CopyTo(reply, 8);
        var fake = new FakeTransport().On(0x5A, reply);

        var c = new MmcDevice(fake).ReadCdCapabilities();

        c.CurrentReadKBs.Should().Be(705);
        c.MaxReadKBs.Should().Be(4234);
    }

    private static byte[] Page2A(int maxRead, int curRead, int curWriteSelected, int[] writeSpeeds)
    {
        var p = new byte[32 + 4 * writeSpeeds.Length];
        p[0] = 0x2A;
        p[1] = (byte)(p.Length - 2);
        p[5] = 0x13; // CD-DA, accurate, C2
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(8), (ushort)maxRead);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(12), 2048);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(14), (ushort)curRead);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(18), 4234);
        p[27] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(28), (ushort)curWriteSelected);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(30), (ushort)writeSpeeds.Length);
        for (var i = 0; i < writeSpeeds.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(32 + 4 * i + 2), (ushort)writeSpeeds[i]);
        }

        return p;
    }
}
