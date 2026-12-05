using System.Buffers.Binary;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

public class ReadPerformanceTests
{
    [Fact]
    public void Cdb_SetStreaming_TypeZeroAndParameterLength()
    {
        // MMC-6 §6.39 SET STREAMING: byte 8 = type (00h performance), bytes 9–10 = parameter list length.
        Cdb.SetStreaming(28).Should().Equal(0xB6, 0, 0, 0, 0, 0, 0, 0, 0x00, 0x00, 0x1C, 0);
    }

    [Fact]
    public void Cdb_GetPerformanceRead_NominalReadPerformanceType0()
    {
        // MMC-6 §6.8 GET PERFORMANCE: byte 1 = 10h (tolerance 10 %, read, nominal), bytes 2–5 start LBA,
        // bytes 8–9 max descriptors, byte 10 type 00h.
        Cdb.GetPerformanceRead(0x01020304, 16).Should().Equal(0xAC, 0x10, 1, 2, 3, 4, 0, 0, 0, 16, 0x00, 0);
    }

    [Fact]
    public void Cdb_ReadCdMsf_EncodesStartAndExclusiveEndMsf()
    {
        // LBA 0 = 00:02:00; 75 sectors later = 00:03:00.
        var c = Cdb.ReadCdMsf(0, 75, c2: true);

        c.Should().HaveCount(12);
        c[0].Should().Be(0xB9);
        c[3..9].Should().Equal(0, 2, 0, 0, 3, 0);
        c[9].Should().Be(0x12);
        Cdb.ReadCdMsf(4500 - 150, 1, c2: false)[3..10].Should().Equal(1, 0, 0, 1, 0, 1, 0x10);
    }

    [Fact]
    public void Descriptor_LaysOutFlagsExtentAndSpeeds()
    {
        var d = StreamingPerformance.Descriptor(0, 359_999, 1_000_000, 1000, 2000, 1000, exact: true, restoreDefaults: true);

        d.Should().HaveCount(28);
        d[0].Should().Be(0x06);
        BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(4)).Should().Be(0);
        BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(8)).Should().Be(359_999);
        BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(12)).Should().Be(1_000_000u);
        BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(16)).Should().Be(1000u);
        BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(20)).Should().Be(2000u);
        BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(24)).Should().Be(1000u);
        StreamingPerformance.Descriptor(0, 1, 1, 1, 1, 1)[0].Should().Be(0);
    }

    [Fact]
    public void ParsePerformance_ReadsDescriptorsUpToDataLength()
    {
        var r = new byte[8 + 2 * 16 + 16]; // a third descriptor beyond the data length is ignored
        BinaryPrimitives.WriteUInt32BigEndian(r, 4 + 2 * 16);
        Put(r.AsSpan(8), 0, 1764, 100_000, 4233);
        Put(r.AsSpan(24), 100_001, 4233, 359_999, 7056);
        Put(r.AsSpan(40), 1, 1, 1, 1);

        StreamingPerformance.ParsePerformance(r).Should().Equal(
            new PerformanceExtent(0, 1764, 100_000, 4233),
            new PerformanceExtent(100_001, 4233, 359_999, 7056));
        StreamingPerformance.ParsePerformance(new byte[4]).Should().BeEmpty();
    }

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
    public void MmcDevice_SetStreaming_SendsDescriptorAsDataOut()
    {
        var fake = new FakeTransport();
        var d = StreamingPerformance.Descriptor(0, 1000, 0xFFFFFFFF, 1000, 0xFFFFFFFF, 1000);

        new MmcDevice(fake).SetStreaming(d);

        var call = fake.CallsOf(0xB6).Should().ContainSingle().Subject;
        call.Cdb[9..11].Should().Equal(0, 28);
        call.DataOut.Should().Equal(d);
        call.DataInLength.Should().Be(0);
        var bad = () => new MmcDevice(fake).SetStreaming(new byte[10]);
        bad.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MmcDevice_GetReadPerformance_ParsesReply_AndThrowsOnCheckCondition()
    {
        var r = new byte[8 + 16];
        BinaryPrimitives.WriteUInt32BigEndian(r, 4 + 16);
        Put(r.AsSpan(8), 0, 2822, 359_999, 7056);
        var fake = new FakeTransport().On(0xAC, r);

        new MmcDevice(fake).GetReadPerformance().Should().Equal(new PerformanceExtent(0, 2822, 359_999, 7056));
        fake.CallsOf(0xAC).Single().Cdb[1].Should().Be(0x10);

        var failing = new FakeTransport().On(0xAC, FakeResponse.Check(5, 0x24, 0));
        var act = () => new MmcDevice(failing).GetReadPerformance();
        act.Should().Throw<OpticalException>();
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

    private static void Put(Span<byte> d, int startLba, int startKBs, int endLba, int endKBs)
    {
        BinaryPrimitives.WriteInt32BigEndian(d, startLba);
        BinaryPrimitives.WriteInt32BigEndian(d[4..], startKBs);
        BinaryPrimitives.WriteInt32BigEndian(d[8..], endLba);
        BinaryPrimitives.WriteInt32BigEndian(d[12..], endKBs);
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
