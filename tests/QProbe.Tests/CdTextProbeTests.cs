using System.Buffers.Binary;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using QProbe;

namespace QProbe.Tests;

public class CdTextProbeTests
{
    [Fact]
    public void Args_CdTextDefaultsToFiveReads()
    {
        var a = ProbeArgs.Parse(["--cdtext"], out var error);

        error.Should().BeNull();
        a!.CdText.Should().BeTrue();
        a.ReadBench.Should().BeFalse();
        a.Reads.Should().Be(ProbeArgs.DefaultReads).And.Be(5);
        a.Drive.Should().BeNull();
    }

    [Fact]
    public void Args_CdTextWithDriveAndReads()
    {
        var a = ProbeArgs.Parse(["--cdtext", "--drive", "F:", "--reads", "12"], out _);

        a!.CdText.Should().BeTrue();
        a.Drive.Should().Be("F:");
        a.Reads.Should().Be(12);
    }

    [Theory]
    [InlineData("--cdtext", "--reads", "0")]
    [InlineData("--cdtext", "--reads", "-3")]
    [InlineData("--cdtext", "--reads", "abc")]
    [InlineData("--cdtext", "--reads", "101")]
    [InlineData("--cdtext", "--reads")]
    [InlineData("--cdtext", "--read-bench")]
    [InlineData("--bogus")]
    public void Args_Invalid_ReturnsNullWithError(params string[] args)
    {
        ProbeArgs.Parse(args, out var error).Should().BeNull();
        error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Args_NoModeWithoutDrive_IsAnError()
    {
        ProbeArgs.Parse([], out var error).Should().BeNull();
        error.Should().NotBeNull();
    }

    [Fact]
    public void Args_ExistingModesStillParse()
    {
        var bench = ProbeArgs.Parse(["--read-bench", "--span", "500", "--budget", "60"], out _);
        bench.Should().Be(new ProbeArgs(null, true, 500, 60, false, ProbeArgs.DefaultReads));

        var probe = ProbeArgs.Parse(["--drive", "E:"], out _);
        probe.Should().Be(new ProbeArgs("E:", false, 2000, 300, false, ProbeArgs.DefaultReads));
    }

    [Fact]
    public void Usage_MentionsCdText()
    {
        ProbeArgs.Usage.Should().Contain("--cdtext").And.Contain("--reads");
    }

    [Fact]
    public void Probe_FlakyPack_ReportedAsReadBackAndMerged()
    {
        var packs = Block().Packs.ToArray();
        var bad = packs.ToArray();
        bad[(2 * CdTextEncoder.PackSize) + 6] ^= 0x20; // pack seq 2: stale CRC
        var drive = new CdTextDrive([Format5(bad), Format5(packs), Format5(packs)]);
        var lines = new List<string>();

        var rc = new CdTextProbe(drive, lines.Add, reads: 3).Run();

        rc.Should().Be(0);
        drive.Cdbs.Should().HaveCount(3).And.OnlyContain(c => c[0] == 0x43 && (c[2] & 0x0F) == 5);
        lines.Should().Contain(l => l.StartsWith("Read 1:", StringComparison.Ordinal) && l.Contains("1 bad CRC (seq 2)", StringComparison.Ordinal)
                                    && l.Contains("missing seq: 2", StringComparison.Ordinal));
        lines.Should().Contain(l => l.StartsWith("Read 2:", StringComparison.Ordinal) && l.Contains("0 bad CRC", StringComparison.Ordinal)
                                    && l.Contains("missing seq: none", StringComparison.Ordinal));
        lines.Should().Contain("Packs bad/missing in every read (disc side): none");
        lines.Should().Contain("Packs bad/missing in some reads only (read-back): 2");
        lines.Should().Contain(l => l.StartsWith("SIZE_INFO (0x8F): character code 0x00 (ISO-8859-1), language 0x0A (Spanish)", StringComparison.Ordinal));
        lines.Should().Contain("  Title/0 = Noches de ruta");
        lines.Should().Contain("  Title/3 = Tres");
    }

    [Fact]
    public void Probe_PersistentBadPack_ReportedAsDiscSide()
    {
        var bad = Block().Packs.ToArray();
        bad[6] ^= 0x20; // pack seq 0
        var drive = new CdTextDrive([Format5(bad)]);
        var lines = new List<string>();

        new CdTextProbe(drive, lines.Add, reads: 2).Run().Should().Be(0);

        lines.Should().Contain("Packs bad/missing in every read (disc side): 0");
        lines.Should().NotContain(l => l.StartsWith("  Title/0 =", StringComparison.Ordinal));
    }

    [Fact]
    public void Probe_DriveRejectsFormat5_ReportsAndFails()
    {
        var drive = new CdTextDrive([]) { Sense = new MmcSense(5, 0x24, 0) };
        var lines = new List<string>();

        new CdTextProbe(drive, lines.Add, reads: 2).Run().Should().Be(1);

        lines.Should().Contain(l => l.StartsWith("Read 1: FAILED", StringComparison.Ordinal) && l.Contains("05/24/00", StringComparison.Ordinal));
        lines.Should().Contain("No read returned CD-Text packs.");
    }

    private static CdTextBlock Block()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        foreach (var title in new[] { "Uno", "Dos", "Tres" })
        {
            var t = new TrackItem { SourcePath = title + ".flac" };
            t.Own[CdTextField.Title] = title;
            p.Tracks.Add(t);
        }

        return CdTextEncoder.Encode(p, new CdTextOptions());
    }

    private static byte[] Format5(byte[] packs)
    {
        var r = new byte[4 + packs.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        packs.CopyTo(r.AsSpan(4));
        return r;
    }

    /// <summary>Answers READ TOC format 5 with the given replies in turn (the last one repeats).</summary>
    private sealed class CdTextDrive(IReadOnlyList<byte[]> replies) : IMmcTransport
    {
        private int _next;

        public List<byte[]> Cdbs { get; } = [];

        public MmcSense? Sense { get; init; }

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
            if (Sense is { } s)
            {
                return new MmcResult(false, s, 0);
            }

            var reply = replies[Math.Min(_next++, replies.Count - 1)];
            var n = Math.Min(reply.Length, dataIn.Length);
            reply.AsSpan(0, n).CopyTo(dataIn);
            return new MmcResult(true, default, n);
        }
    }
}
