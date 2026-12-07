using System.Buffers.Binary;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace QProbe.Tests;

/// <summary>The read bench's own commands (moved out of MusicBurner.Optical, which never sends them).</summary>
public class BenchCommandsTests
{
    [Fact]
    public void Cdb_SetStreaming_TypeZeroAndParameterLength()
    {
        // MMC-6 §6.39 SET STREAMING: byte 8 = type (00h performance), bytes 9–10 = parameter list length.
        BenchCdb.SetStreaming(28).Should().Equal(0xB6, 0, 0, 0, 0, 0, 0, 0, 0x00, 0x00, 0x1C, 0);
    }

    [Fact]
    public void Cdb_GetPerformanceRead_NominalReadPerformanceType0()
    {
        // MMC-6 §6.8 GET PERFORMANCE: byte 1 = 10h (tolerance 10 %, read, nominal), bytes 2–5 start LBA,
        // bytes 8–9 max descriptors, byte 10 type 00h.
        BenchCdb.GetPerformanceRead(0x01020304, 16).Should().Equal(0xAC, 0x10, 1, 2, 3, 4, 0, 0, 0, 16, 0x00, 0);
    }

    [Fact]
    public void Cdb_ReadCdMsf_EncodesStartAndExclusiveEndMsf()
    {
        // LBA 0 = 00:02:00; 75 sectors later = 00:03:00.
        var c = BenchCdb.ReadCdMsf(0, 75, c2: true);

        c.Should().HaveCount(12);
        c[0].Should().Be(0xB9);
        c[3..9].Should().Equal(0, 2, 0, 0, 3, 0);
        c[9].Should().Be(0x12);
        BenchCdb.ReadCdMsf(4500 - 150, 1, c2: false)[3..10].Should().Equal(1, 0, 0, 1, 0, 1, 0x10);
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
    public void SetStreaming_SendsDescriptorAsDataOut()
    {
        var drive = new OneReplyDrive([]);
        var d = StreamingPerformance.Descriptor(0, 1000, 0xFFFFFFFF, 1000, 0xFFFFFFFF, 1000);

        new MmcDevice(drive).SetStreaming(d);

        drive.LastCdb![0].Should().Be(0xB6);
        drive.LastCdb[9..11].Should().Equal(0, 28);
        drive.LastDataOut.Should().Equal(d);
        var bad = () => new MmcDevice(drive).SetStreaming(new byte[10]);
        bad.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void GetReadPerformance_ParsesReply_AndThrowsOnCheckCondition()
    {
        var r = new byte[8 + 16];
        BinaryPrimitives.WriteUInt32BigEndian(r, 4 + 16);
        Put(r.AsSpan(8), 0, 2822, 359_999, 7056);
        var drive = new OneReplyDrive(r);

        new MmcDevice(drive).GetReadPerformance().Should().Equal(new PerformanceExtent(0, 2822, 359_999, 7056));
        drive.LastCdb![0].Should().Be(0xAC);
        drive.LastCdb[1].Should().Be(0x10);

        var failing = new OneReplyDrive([], new MmcSense(5, 0x24, 0));
        var act = () => new MmcDevice(failing).GetReadPerformance();
        act.Should().Throw<OpticalException>();
    }

    private static void Put(Span<byte> d, int startLba, int startKBs, int endLba, int endKBs)
    {
        BinaryPrimitives.WriteInt32BigEndian(d, startLba);
        BinaryPrimitives.WriteInt32BigEndian(d[4..], startKBs);
        BinaryPrimitives.WriteInt32BigEndian(d[8..], endLba);
        BinaryPrimitives.WriteInt32BigEndian(d[12..], endKBs);
    }

    /// <summary>Answers every command with <paramref name="reply"/>, or CHECK CONDITION with <paramref name="sense"/>.</summary>
    private sealed class OneReplyDrive(byte[] reply, MmcSense? sense = null) : IMmcTransport
    {
        public byte[]? LastCdb { get; private set; }

        public byte[]? LastDataOut { get; private set; }

        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName)
        {
        }

        public void ReleaseExclusive()
        {
        }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            LastCdb = cdb.ToArray();
            LastDataOut = dataOut.ToArray();
            if (sense is { } s)
            {
                return new MmcResult(false, s, 0);
            }

            var n = Math.Min(reply.Length, dataIn.Length);
            reply.AsSpan(0, n).CopyTo(dataIn);
            return new MmcResult(true, default, n);
        }

        public void Dispose()
        {
        }
    }
}
