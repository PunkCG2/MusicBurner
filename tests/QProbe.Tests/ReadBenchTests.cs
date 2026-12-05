using System.Buffers.Binary;
using MusicBurner.Optical;
using QProbe;

namespace QProbe.Tests;

public class ReadBenchTests
{
    [Theory]
    [InlineData(new byte[] { 0x2A, 0, 0, 0, 0, 0, 0, 0, 1, 0 })]               // WRITE(10)
    [InlineData(new byte[] { 0x55, 0x10, 0, 0, 0, 0, 0, 0, 8, 0 })]            // MODE SELECT(10)
    [InlineData(new byte[] { 0xA1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]         // BLANK
    [InlineData(new byte[] { 0x1B, 0, 0, 0, 2, 0 })]                           // START STOP UNIT (eject)
    [InlineData(new byte[] { 0x35, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]               // SYNCHRONIZE CACHE
    [InlineData(new byte[] { 0x5D, 0, 0, 0, 0, 0, 0, 0, 16, 0 })]              // SEND CUE SHEET
    [InlineData(new byte[] { 0x5B, 0, 2, 0, 0, 0, 0, 0, 0, 0 })]               // CLOSE TRACK/SESSION
    [InlineData(new byte[] { 0x54, 1, 0, 0, 0, 0, 0, 0, 0, 0 })]               // SEND OPC INFORMATION
    [InlineData(new byte[] { 0x1E, 0, 0, 0, 1, 0 })]                           // PREVENT ALLOW MEDIUM REMOVAL
    public void Guard_RefusesWritingCommands_WithoutReachingTheDrive(byte[] cdb)
    {
        var inner = new SimDrive(30000);
        var guard = new ReadOnlyGuard(inner);

        var act = () => guard.Execute(cdb, default, cdb[0] is 0x2A or 0x55 or 0x5D ? new byte[8] : default, TimeSpan.FromSeconds(1));

        act.Should().Throw<InvalidOperationException>();
        inner.Cdbs.Should().BeEmpty();
    }

    [Fact]
    public void Guard_AllowsReadsAndSpeedRequests_ButNoOtherDataOut()
    {
        ReadOnlyGuard.IsAllowed([0xBE, 0, 0, 0, 0, 0, 0, 0, 24, 0x12, 0, 0], 0, out _).Should().BeTrue();
        ReadOnlyGuard.IsAllowed([0xBB, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0], 0, out _).Should().BeTrue();
        ReadOnlyGuard.IsAllowed([0xB6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 28, 0], 28, out _).Should().BeTrue();
        ReadOnlyGuard.IsAllowed([0xB6, 0, 0, 0, 0, 0, 0, 0, 5, 0, 28, 0], 28, out _).Should().BeFalse("only type 00h");
        ReadOnlyGuard.IsAllowed([0xB6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 28, 0], 100, out _).Should().BeFalse();
        ReadOnlyGuard.IsAllowed([0x5A, 0x08, 0x2A, 0, 0, 0, 0, 2, 0, 0], 4, out _).Should().BeFalse("data-out on a read command");
        var guard = new ReadOnlyGuard(new SimDrive(30000));
        var acquire = () => guard.AcquireExclusive("x");
        acquire.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void BenchMath_SpeedPercentilesChunksAndZones()
    {
        BenchMath.XSpeed(75, 1000).Should().BeApproximately(1.0, 1e-9);
        BenchMath.XSpeed(750, 500).Should().BeApproximately(20.0, 1e-9);
        BenchMath.XSpeed(10, 0).Should().Be(0);

        double[] v = [5, 1, 4, 2, 3, 100, 6, 7, 8, 9];
        BenchMath.Percentile(v, 50).Should().Be(5);
        BenchMath.Percentile(v, 95).Should().Be(100);
        BenchMath.Percentile([], 50).Should().Be(0);

        BenchMath.MaxChunk(65536, c2: true).Should().Be(24);
        BenchMath.MaxChunk(65536, c2: false).Should().Be(27);

        BenchMath.Zones(141_000, 2000).Should().Be((2000, 0, 69_500, 138_999));
        BenchMath.Zones(3000, 2000).Span.Should().Be(1000);
    }

    [Fact]
    public void Bench_RunsAgainstSimulatedDrive_UsingOnlyReadOnlyCommands()
    {
        var sim = new SimDrive(20000);
        var lines = new List<string>();

        var rc = new ReadBench(sim, lines.Add, span: 300, TimeSpan.FromSeconds(60), CancellationToken.None).Run();

        rc.Should().Be(0);
        sim.Cdbs.Select(c => c[0]).Distinct().Should().OnlyContain(op =>
            op == 0x00 || op == 0x12 || op == 0x43 || op == 0x46 || op == 0x5A || op == 0xAC || op == 0xB6 ||
            op == 0xB9 || op == 0xBB || op == 0xBE);
        sim.DataOutOpcodes.Should().OnlyContain(op => op == 0xB6);
        sim.Cdbs.Should().Contain(c => c[0] == 0xBE && c[9] == 0x12).And.Contain(c => c[0] == 0xBE && c[9] == 0x10);
        lines.Should().Contain(l => l.StartsWith("A as-is", StringComparison.Ordinal));
        lines.Should().Contain(l => l.Contains("SET STREAMING", StringComparison.Ordinal) && l.Contains("OK", StringComparison.Ordinal));
        lines.Should().Contain(l => l.Contains("Page 2Ah (after CDSPEED-FFFF)", StringComparison.Ordinal));
        lines.Should().Contain(l => l.Contains("=== SUMMARY ===", StringComparison.Ordinal));
        lines.Should().NotContain(l => l.Contains(" err ", StringComparison.Ordinal) && !l.Contains(" err 0", StringComparison.Ordinal));
    }

    [Fact]
    public void Bench_Cancelled_StopsAndStillPrintsSummary()
    {
        using var cts = new CancellationTokenSource();
        var sim = new SimDrive(20000) { OnReadCd = cts.Cancel };
        var lines = new List<string>();

        var rc = new ReadBench(sim, lines.Add, span: 300, TimeSpan.FromSeconds(60), cts.Token).Run();

        rc.Should().Be(0);
        lines.Should().Contain(l => l.Contains("Cancelled", StringComparison.Ordinal));
        lines.Should().Contain(l => l.Contains("=== SUMMARY ===", StringComparison.Ordinal));
        sim.Cdbs.Count(c => c[0] == 0xBE).Should().Be(1);
    }

    /// <summary>Instant in-memory audio CD drive with <c>leadOut</c> sectors.</summary>
    private sealed class SimDrive(int leadOut) : IMmcTransport
    {
        public List<byte[]> Cdbs { get; } = [];

        public List<byte> DataOutOpcodes { get; } = [];

        public Action? OnReadCd { get; init; }

        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName) => throw new InvalidOperationException("not expected");

        public void ReleaseExclusive()
        {
        }

        public void Dispose()
        {
        }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            Cdbs.Add(cdb.ToArray());
            if (!dataOut.IsEmpty)
            {
                DataOutOpcodes.Add(cdb[0]);
            }

            byte[] reply;
            switch (cdb[0])
            {
                case 0x12:
                    reply = new byte[96];
                    "HL-DT-ST"u8.CopyTo(reply.AsSpan(8));
                    "DVD+-RW GU90N   "u8.CopyTo(reply.AsSpan(16));
                    "A1C2"u8.CopyTo(reply.AsSpan(32));
                    break;
                case 0x43:
                    reply = new byte[4 + 2 * 8];
                    reply[1] = 18;
                    reply[2] = 1;
                    reply[3] = 1;
                    reply[4 + 1] = 0x10;
                    reply[4 + 2] = 1;
                    reply[12 + 1] = 0x10;
                    reply[12 + 2] = 0xAA;
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(12 + 4), leadOut);
                    break;
                case 0x5A:
                    reply = new byte[8 + 32];
                    BinaryPrimitives.WriteUInt16BigEndian(reply, (ushort)(reply.Length - 2));
                    reply[8] = 0x2A;
                    reply[9] = 30;
                    reply[8 + 5] = 0x13;
                    BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(8 + 8), 4234);
                    BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(8 + 14), 1764);
                    break;
                case 0xAC:
                    reply = new byte[8 + 16];
                    BinaryPrimitives.WriteUInt32BigEndian(reply, 20);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(12), 1764);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(16), leadOut - 1);
                    BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(20), 4234);
                    break;
                case 0xBE:
                case 0xB9:
                    OnReadCd?.Invoke();
                    var n = cdb[0] == 0xBE ? (cdb[6] << 16) | (cdb[7] << 8) | cdb[8] : 0;
                    var size = 2352 + ((cdb[9] & 0x02) != 0 ? 294 : 0);
                    var bytes = cdb[0] == 0xBE ? n * size : dataIn.Length;
                    return new MmcResult(true, default, Math.Min(bytes, dataIn.Length));
                default:
                    reply = [];
                    break;
            }

            var len = Math.Min(reply.Length, dataIn.Length);
            reply.AsSpan(0, len).CopyTo(dataIn);
            return new MmcResult(true, default, len);
        }
    }
}
