using System.Buffers.Binary;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

/// <summary>Deterministic PCM image: every byte is a function of its absolute position.</summary>
internal sealed class PatternPcmImage(long totalFrames) : IPcmImage
{
    public long TotalFrames { get; } = totalFrames;

    public static byte ByteAt(long pos) => (byte)((pos * 31 + (pos >> 11)) & 0xFF);

    public int Read(long frameOffset, Span<byte> dest)
    {
        var frames = Math.Clamp(TotalFrames - frameOffset, 0, dest.Length / 4);
        var n = (int)frames * 4;
        var start = frameOffset * 4;
        for (var i = 0; i < n; i++)
        {
            dest[i] = ByteAt(start + i);
        }

        return n;
    }
}

/// <summary>Synchronous progress sink (Progress&lt;T&gt; would post asynchronously).</summary>
internal sealed class ListProgress : IProgress<BurnProgress>
{
    public List<BurnProgress> Items { get; } = [];

    public void Report(BurnProgress value) => Items.Add(value);
}

public class SaoBurnerTests
{
    private const long LeadOut = 700;
    private static readonly CdTextBlock Text = new(0x09, new byte[18 * 4]);

    // Three distinct 96-byte lead-in sectors so cycling is observable.
    private static byte[] LeadInStub(CdTextBlock _)
    {
        var r = new byte[3 * 96];
        for (var i = 0; i < r.Length; i++)
        {
            r[i] = (byte)(i / 96 + 1);
        }

        return r;
    }

    private static DiscLayout Layout() => new(
    [
        new TrackLayout(1, -150, 0, 400, 150 * 588, null),
        new TrackLayout(2, 400, 400, LeadOut, 550 * 588, null),
    ], LeadOut, null);

    private static PatternPcmImage Image() => new((LeadOut + 150) * 588);

    private static SaoBurner Burner() => new(LeadInStub, _ => { }) { Delay = _ => { } };

    private static FakeTransport Burn(FakeTransport t, BurnOptions? o = null, CdTextBlock? text = null,
                                      ListProgress? p = null, CancellationToken ct = default)
    {
        Burner().Burn(t, Layout(), Image(), text, o ?? new BurnOptions(24, false, true), p ?? new ListProgress(), ct);
        return t;
    }

    private static int WriteLba(FakeCall c) => BinaryPrimitives.ReadInt32BigEndian(c.Cdb.AsSpan(2));

    private static int WriteSectors(FakeCall c) => BinaryPrimitives.ReadUInt16BigEndian(c.Cdb.AsSpan(7));

    [Fact]
    public void Burn_SendsCommandsInOrder()
    {
        var t = Burn(SyntheticDrive.BlankCdr(), text: Text);

        // READ BUFFER CAPACITY (5Ch) is pacing only; consecutive WRITEs collapse to one.
        var seq = new List<byte>();
        foreach (var op in t.Opcodes.Where(o => o != 0x5C))
        {
            if (seq.Count == 0 || seq[^1] != op || op != 0x2A)
            {
                seq.Add(op);
            }
        }

        // Deviations from the brief's list (see task-5 report): MODE SENSE (5Ah) precedes MODE SELECT because
        // SPC-4 requires the page length sent in MODE SELECT to equal the one the drive reports, and SEND OPC
        // INFORMATION (54h) follows MODE SELECT (spec §9.3; tolerated if unsupported, skipped in simulation).
        // MODE SENSE 2Ah after SET CD SPEED reads the speed actually selected (diagnostics only), and page 05h is read
        // back after MODE SELECT to check the drive honoured it.
        seq.Should().Equal(0x00, 0x51, 0x43, 0xBB, 0x5A, 0x5A, 0x55, 0x5A, 0x54, 0x5D, 0x1E, 0x2A, 0x35, 0x1E);

        var prevents = t.CallsOf(0x1E);
        prevents[0].Cdb[4].Should().Be(1);
        prevents[1].Cdb[4].Should().Be(0);

        var writes = t.CallsOf(0x2A);
        WriteLba(writes[0]).Should().Be((int)SyntheticDrive.LeadInLba);
        writes.Should().Contain(w => WriteLba(w) == -150);
        writes.Should().Contain(w => WriteLba(w) == 0);
        t.Calls.IndexOf(prevents[0]).Should().BeLessThan(t.Calls.IndexOf(writes[0]));
        t.Calls.IndexOf(prevents[1]).Should().BeGreaterThan(t.Calls.IndexOf(t.CallsOf(0x35).Single()));

        t.Events[0].Should().Be("acquire");
        t.Events[^1].Should().Be("release");
    }

    [Fact]
    public void Burn_SetCdSpeed_ConvertsXToKbps()
    {
        var t = Burn(SyntheticDrive.BlankCdr());

        t.CallsOf(0xBB).Single().Cdb.Should().Equal(Cdb.SetCdSpeed(0xFFFF, 4234));
    }

    [Theory]
    [InlineData(false, false, 0x02)]
    [InlineData(true, false, 0x12)]
    [InlineData(false, true, 0x42)]
    [InlineData(true, true, 0x52)]
    public void Burn_ModeSelectPage05_SaoTestWriteBufe(bool testWrite, bool bufe, byte expected)
    {
        var t = SyntheticDrive.BlankCdr();

        Burn(t, new BurnOptions(24, testWrite, bufe));

        // MMC-6 §7.5.4 Write Parameters page: byte 2 = BUFE(6) LS_V(5) TestWrite(4) WriteType(0–3), 02h = SAO.
        var data = t.CallsOf(0x55).Single().DataOut;
        var page = data.AsSpan(8);
        page[0].Should().Be(0x05, "PS must be zero in MODE SELECT");
        page[1].Should().Be(0x32, "the page length reported by MODE SENSE is preserved");
        page[2].Should().Be(expected);
        page[3].Should().Be(0x00, "no multi-session, no FP, no copy, audio track mode 0");
        page[4].Should().Be(0x00, "data block type 0 (raw 2352)");
        page[8].Should().Be(0x00, "session format CD-DA/CD-ROM");
    }

    private static FakeCall[] ModeSenses(FakeTransport t, byte page) =>
        t.CallsOf(0x5A).Where(c => (c.Cdb[2] & 0x3F) == page).ToArray();

    // Page 05h the drive reports after MODE SELECT, regardless of what was selected.
    private static FakeTransport ReadBack(FakeTransport t, byte byte2, byte byte4 = 0x00)
    {
        var page = SyntheticDrive.ModeSenseWriteParameters().AsSpan(8).ToArray();
        page[2] = byte2;
        page[3] = 0x00;
        page[4] = byte4;
        t.On(c => c[0] == 0x5A && (c[2] & 0x3F) == 0x05, _ => FakeResponse.Data(SyntheticDrive.ModeSenseResponse(page)));
        return t;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Burn_Page05ReadBackHonoured_Continues(bool testWrite)
    {
        var t = Burn(SyntheticDrive.BlankCdr(), new BurnOptions(24, testWrite, true));

        var senses = ModeSenses(t, 0x05);
        senses.Should().HaveCount(2);
        var select = t.Calls.IndexOf(t.CallsOf(0x55).Single());
        t.Calls.IndexOf(senses[1]).Should().BeGreaterThan(select);
        t.Calls.IndexOf(senses[1]).Should().BeLessThan(t.Calls.IndexOf(t.CallsOf(0x5D).Single()));
        t.CallsOf(0x35).Should().ContainSingle();
    }

    [Fact]
    public void Burn_DriveReportsTestWriteOff_ThrowsBeforeCueSheetAndWrites()
    {
        var t = ReadBack(SyntheticDrive.BlankCdr(), byte2: 0x42); // BUFE | SAO, TW=0

        var act = () => Burn(t, new BurnOptions(24, true, true));

        var ex = act.Should().Throw<BurnException>().Which;
        ex.Code.Should().Be("WriteParametersNotHonored");
        ex.Message.Should().Contain("8532420000");
        t.CallsOf(0x5D).Should().BeEmpty();
        t.CallsOf(0x2A).Should().BeEmpty();
        t.CallsOf(0x35).Should().BeEmpty("nothing was written");
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_DriveReportsTestWriteOn_WhenRealBurnRequested_Throws()
    {
        var t = ReadBack(SyntheticDrive.BlankCdr(), byte2: 0x52);

        var act = () => Burn(t, new BurnOptions(24, false, true));

        act.Should().Throw<BurnException>().Which.Code.Should().Be("WriteParametersNotHonored");
        t.CallsOf(0x5D).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x41, 0x00)] // BUFE | TAO
    [InlineData(0x42, 0x08)] // SAO, data block type 8 (mode 1)
    public void Burn_DriveReportsOtherWriteTypeOrBlockType_Throws(byte byte2, byte byte4)
    {
        var t = ReadBack(SyntheticDrive.BlankCdr(), byte2, byte4);

        var act = () => Burn(t, new BurnOptions(24, false, true));

        act.Should().Throw<BurnException>().Which.Code.Should().Be("WriteParametersNotHonored");
        t.CallsOf(0x5D).Should().BeEmpty();
        t.CallsOf(0x2A).Should().BeEmpty();
    }

    [Fact]
    public void Burn_Diagnostics_ReportReadBackPageAndCurrentWriteSpeed()
    {
        var lines = new List<string>();
        var burner = new SaoBurner(LeadInStub, lines.Add) { Delay = _ => { } };

        burner.Burn(SyntheticDrive.BlankCdr(), Layout(), Image(), null, new BurnOptions(24, false, true),
                    new ListProgress(), CancellationToken.None);

        lines.Should().Contain(l => l.Contains("05h") && l.Contains("8532420000"));
        lines.Should().Contain(l => l.Contains("4234 kB/s"));
    }

    [Fact]
    public void Burn_SpeedReadAfterSetCdSpeed()
    {
        var t = Burn(SyntheticDrive.BlankCdr());

        var speed = t.Calls.IndexOf(ModeSenses(t, 0x2A).Single());
        speed.Should().Be(t.Calls.IndexOf(t.CallsOf(0xBB).Single()) + 1);
    }

    [Fact]
    public void Burn_NoDiagnostics_SkipsSpeedQueryButStillReadsPage05Back()
    {
        var t = SyntheticDrive.BlankCdr();

        new SaoBurner(LeadInStub) { Delay = _ => { } }.Burn(
            t, Layout(), Image(), null, new BurnOptions(24, false, true), new ListProgress(), CancellationToken.None);

        ModeSenses(t, 0x2A).Should().BeEmpty();
        ModeSenses(t, 0x05).Should().HaveCount(2);
    }

    [Fact]
    public void Burn_CapabilitiesPageUnavailable_IsTolerated()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(c => c[0] == 0x5A && (c[2] & 0x3F) == 0x2A, _ => FakeResponse.Check(5, 0x24, 0));
        var lines = new List<string>();

        new SaoBurner(LeadInStub, lines.Add) { Delay = _ => { } }.Burn(
            t, Layout(), Image(), null, new BurnOptions(24, false, true), new ListProgress(), CancellationToken.None);

        t.CallsOf(0x35).Should().ContainSingle();
        lines.Should().Contain(l => l.Contains("2Ah"));
    }

    [Fact]
    public void Burn_LeadInCyclesCdTextToFillLeadIn()
    {
        var t = Burn(SyntheticDrive.BlankCdr(), text: Text);
        var leadIn = LeadInStub(Text);
        var leadInSectors = leadIn.Length / 96;

        var writes = t.CallsOf(0x2A).Where(w => WriteLba(w) < -150).ToList();
        writes.Sum(WriteSectors).Should().Be((int)(-SyntheticDrive.LeadInLba - 150));

        var expectedLba = (int)SyntheticDrive.LeadInLba;
        var sector = 0;
        foreach (var w in writes)
        {
            WriteLba(w).Should().Be(expectedLba);
            w.DataOut.Length.Should().Be(WriteSectors(w) * 96);
            for (var i = 0; i < WriteSectors(w); i++, sector++)
            {
                var src = leadIn.AsSpan(sector % leadInSectors * 96, 96);
                w.DataOut.AsSpan(i * 96, 96).SequenceEqual(src).Should().BeTrue($"lead-in sector {sector}");
            }

            expectedLba += WriteSectors(w);
        }

        expectedLba.Should().Be(-150);
    }

    [Fact]
    public void Burn_NoCdText_SkipsLeadInAndUsesDataForm01()
    {
        var t = Burn(SyntheticDrive.BlankCdr());

        t.CallsOf(0x2A).Should().OnlyContain(w => WriteLba(w) >= -150);
        t.CallsOf(0x5D).Single().DataOut[3].Should().Be(0x01);
    }

    [Fact]
    public void Burn_ProgramArea_WritesImageInOrder()
    {
        var t = Burn(SyntheticDrive.BlankCdr(), text: Text);

        var writes = t.CallsOf(0x2A).Where(w => WriteLba(w) >= -150).ToList();
        var lba = -150;
        foreach (var w in writes)
        {
            WriteLba(w).Should().Be(lba);
            w.DataOut.Length.Should().Be(WriteSectors(w) * 2352);
            var start = (long)(lba + 150) * 2352;
            for (var i = 0; i < w.DataOut.Length; i += 997)
            {
                w.DataOut[i].Should().Be(PatternPcmImage.ByteAt(start + i));
            }

            lba += WriteSectors(w);
        }

        lba.Should().Be((int)LeadOut);
    }

    [Fact]
    public void Burn_WriteChunks_NeverExceedMaxTransfer()
    {
        var t = SyntheticDrive.BlankCdr();
        t.MaxTransferBytes = 65536;

        Burn(t, text: Text);

        t.CallsOf(0x2A).Should().OnlyContain(w => w.DataOut.Length <= 65536);
        t.CallsOf(0x2A).Where(w => WriteLba(w) >= -150).Should().OnlyContain(w => WriteSectors(w) <= 27);
        t.CallsOf(0x2A).Should().OnlyContain(w => w.Timeout == TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Burn_SmallerMaxTransfer_IsHonoured()
    {
        var t = SyntheticDrive.BlankCdr();
        t.MaxTransferBytes = 32768;

        Burn(t, text: Text);

        t.CallsOf(0x2A).Should().OnlyContain(w => w.DataOut.Length <= 32768);
    }

    [Fact]
    public void Burn_TransportThrowsMidWrite_ReleasesExclusiveAndRethrowsBurnException()
    {
        var t = SyntheticDrive.BlankCdr();
        var writes = 0;
        t.ThrowWhen(c => c.Opcode == 0x2A && ++writes == 3, () => new IOException("USB bridge reset"));

        var act = () => Burn(t, text: Text);

        var ex = act.Should().Throw<BurnException>().Which;
        ex.Should().BeAssignableTo<OpticalException>();
        ex.Cause.Should().BeOfType<IOException>();
        t.ExclusiveHeld.Should().BeFalse();
        t.Events[^1].Should().Be("release");
        t.CallsOf(0x1E).Last().Cdb[4].Should().Be(0, "the tray is unlocked again");
        t.CallsOf(0x2A).Should().HaveCount(3);
        var sync = t.Calls.IndexOf(t.CallsOf(0x35).Single());
        sync.Should().BeLessThan(t.Calls.IndexOf(t.CallsOf(0x1E).Last()), "the abort flush precedes ALLOW");
        t.CallsOf(0x35).Single().Timeout.Should().Be(SaoBurner.AbortFlushTimeout);
    }

    [Fact]
    public void Burn_DriveError_WrapsSenseInBurnException()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x2A, FakeResponse.Check(3, 0x0C, 0x09));

        var act = () => Burn(t);

        var ex = act.Should().Throw<BurnException>().Which;
        ex.Sense.Should().Be(new MmcSense(3, 0x0C, 0x09));
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_Cancelled_StopsBetweenWritesAndThrowsOperationCanceled()
    {
        var t = SyntheticDrive.BlankCdr();
        using var cts = new CancellationTokenSource();
        var writes = 0;
        t.On(c => c[0] == 0x2A, _ =>
        {
            if (++writes == 5)
            {
                cts.Cancel();
            }

            return FakeResponse.Ok;
        });

        var act = () => Burn(t, text: Text, ct: cts.Token);

        act.Should().Throw<OperationCanceledException>();
        t.CallsOf(0x2A).Should().HaveCount(5);
        var sync = t.CallsOf(0x35).Should().ContainSingle("writes had started, so the drive is flushed").Subject;
        t.Calls.IndexOf(sync).Should().BeLessThan(t.Calls.IndexOf(t.CallsOf(0x1E).Last()));
        sync.Timeout.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(120), "an abort must not block for 15 min");
        t.ExclusiveHeld.Should().BeFalse();
        t.CallsOf(0x1E).Last().Cdb[4].Should().Be(0);
    }

    [Fact]
    public void Burn_TestWrite_DoesNotJudgeBlanknessAndAsksForReload()
    {
        // GU90N: after a simulation the drive reports a phantom CLOSED disc until it is ejected and reinserted.
        var t = SyntheticDrive.BlankCdr();
        var reads = 0;
        t.On(c => c[0] == 0x51, _ => FakeResponse.Data(SyntheticDrive.DiscInformation(status: (byte)(++reads == 1 ? 0 : 2))));
        var p = new ListProgress();

        Burn(t, new BurnOptions(24, true, true), p: p);

        t.CallsOf(0x51).Should().ContainSingle("only the pre-burn blank check; the post-simulation state is not trusted");
        p.Items[^1].Should().Be(new BurnProgress(BurnPhase.SimulationNeedsReload, 1));
        p.Items.Should().NotContain(x => x.Phase == BurnPhase.Done, "the simulation is not confirmed until the reload check");
        t.Opcodes.Should().NotContain(0x1B, "the burner never ejects; the caller does");
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_RealBurn_EndsWithDone()
    {
        var p = new ListProgress();

        Burn(SyntheticDrive.BlankCdr(), p: p);

        p.Items[^1].Should().Be(new BurnProgress(BurnPhase.Done, 1));
    }

    [Fact]
    public void Burn_DiscNotBlank_ThrowsBeforeWriting()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x51, SyntheticDrive.DiscInformation(status: 2));

        var act = () => Burn(t);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("DiscNotBlank");
        t.CallsOf(0x2A).Should().BeEmpty();
        t.CallsOf(0x35).Should().BeEmpty("nothing was written");
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_OpcUnsupported_IsTolerated()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x54, FakeResponse.Check(5, 0x20, 0));

        Burn(t);

        t.CallsOf(0x35).Should().ContainSingle();
    }

    [Fact]
    public void Burn_ImageSizeMismatch_ThrowsArgumentBeforeTouchingDrive()
    {
        var t = SyntheticDrive.BlankCdr();

        var act = () => Burner().Burn(t, Layout(), new PatternPcmImage(10), null, new BurnOptions(24, false, true),
                                      new ListProgress(), CancellationToken.None);

        act.Should().Throw<ArgumentException>();
        t.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Burn_SynchronizeCacheUsesLongTimeout()
    {
        var t = Burn(SyntheticDrive.BlankCdr());

        t.CallsOf(0x35).Single().Timeout.Should().Be(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Burn_PollsBufferEvery16Writes_AndWaitsWhenNearlyFull()
    {
        var t = SyntheticDrive.BlankCdr();
        var polls = 0;
        t.On(c => c[0] == 0x5C, _ => FakeResponse.Data(
            ++polls <= 2 ? SyntheticDrive.BufferCapacity(1000, 100) : SyntheticDrive.BufferCapacity(1000, 900)));
        var delays = new List<TimeSpan>();
        var burner = new SaoBurner(LeadInStub) { Delay = delays.Add };

        burner.Burn(t, Layout(), Image(), null, new BurnOptions(24, false, true), new ListProgress(), CancellationToken.None);

        delays.Should().HaveCount(2).And.OnlyContain(d => d == TimeSpan.FromMilliseconds(50));
        var writesBeforeFirstPoll = t.Opcodes.TakeWhile(o => o != 0x5C).Count(o => o == 0x2A);
        writesBeforeFirstPoll.Should().Be(16);
    }

    [Fact]
    public void Burn_LongWriteInProgress_RetriesWrite()
    {
        var t = SyntheticDrive.BlankCdr();
        t.Once(c => c[0] == 0x2A, FakeResponse.Check(2, 0x04, 0x08));

        Burn(t);

        var writes = t.CallsOf(0x2A);
        WriteLba(writes[0]).Should().Be(-150);
        WriteLba(writes[1]).Should().Be(-150, "the rejected WRITE is repeated");
    }

    [Fact]
    public void Burn_ReportsPhasesInOrder()
    {
        var p = new ListProgress();

        Burn(SyntheticDrive.BlankCdr(), text: Text, p: p);

        var phases = p.Items.Select(i => i.Phase).Distinct().ToList();
        phases.Should().Equal(BurnPhase.Preparing, BurnPhase.LeadIn, BurnPhase.Program, BurnPhase.Finalizing, BurnPhase.Done);
        p.Items.Should().OnlyContain(i => i.Fraction >= 0 && i.Fraction <= 1);
        p.Items.Where(i => i.Phase == BurnPhase.Program).Select(i => i.Fraction).Should().BeInAscendingOrder();
        p.Items.Last(i => i.Phase == BurnPhase.Program).Fraction.Should().Be(1);
    }

    [Fact]
    public void Burn_CdTextWithoutAtip_ThrowsNoAtipBeforeCueSheet()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(c => c[0] == 0x43, _ => FakeResponse.Check(5, 0x24, 0));

        var act = () => Burn(t, text: Text);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("NoAtip");
        t.CallsOf(0x5D).Should().BeEmpty();
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_CdTextWithAtipLeadInNotBeforePregap_ThrowsNoAtip()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(c => c[0] == 0x43, _ => FakeResponse.Data(new byte[28])); // lead-in 00:00:00 = LBA −150

        var act = () => Burn(t, text: Text);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("NoAtip");
        t.CallsOf(0x5D).Should().BeEmpty();
    }

    [Fact]
    public void Burn_NoCdText_AtipFailureIsTolerated()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(c => c[0] == 0x43, _ => FakeResponse.Check(5, 0x24, 0));

        Burn(t);

        t.CallsOf(0x35).Should().ContainSingle();
    }

    [Fact]
    public void Burn_LayoutBeyondLastPossibleLeadOut_ThrowsOverCapacity()
    {
        var t = SyntheticDrive.BlankCdr();
        var atip = SyntheticDrive.Atip();
        atip[12] = 0;
        atip[13] = 9;
        atip[14] = 0; // last possible lead-out 00:09:00 = LBA 525 < layout lead-out 700
        t.On(c => c[0] == 0x43, _ => FakeResponse.Data(atip));

        var act = () => Burn(t);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("OverCapacity");
        t.CallsOf(0x5D).Should().BeEmpty();
    }

    [Fact]
    public void Burn_TestWrite_SkipsOpc()
    {
        var t = Burn(SyntheticDrive.BlankCdr(), new BurnOptions(24, true, true));

        t.CallsOf(0x54).Should().BeEmpty();
    }

    [Fact]
    public void Burn_Opc_SentAfterModeSelectAndBeforeCueSheet()
    {
        var t = Burn(SyntheticDrive.BlankCdr());

        var opc = t.Calls.IndexOf(t.CallsOf(0x54).Single());
        opc.Should().BeGreaterThan(t.Calls.IndexOf(t.CallsOf(0x55).Single()));
        opc.Should().BeLessThan(t.Calls.IndexOf(t.CallsOf(0x5D).Single()));
    }

    [Fact]
    public void Burn_ExclusiveAccessDenied_ThrowsBurnExceptionWithoutRelease()
    {
        var t = SyntheticDrive.BlankCdr();
        t.AcquireFailure = new IOException("drive in use");

        var act = () => Burn(t);

        var ex = act.Should().Throw<BurnException>().Which;
        ex.Code.Should().Be("ExclusiveAccessDenied");
        ex.Cause.Should().BeOfType<IOException>();
        t.Calls.Should().BeEmpty();
        t.Events.Should().NotContain("release");
    }

    [Fact]
    public void Burn_UnitAttentionThenReady_Proceeds()
    {
        var t = SyntheticDrive.BlankCdr();
        t.Once(c => c[0] == 0x00, FakeResponse.Check(6, 0x28, 0));
        t.Once(c => c[0] == 0x00, FakeResponse.Check(2, 0x04, 0x01));

        Burn(t);

        t.CallsOf(0x00).Should().HaveCount(3);
        t.CallsOf(0x35).Should().ContainSingle();
    }

    [Fact]
    public void Burn_NoDisc_ThrowsNoDisc()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(0x00, FakeResponse.Check(2, 0x3A, 0));

        var act = () => Burn(t);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("NoDisc");
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Burn_AllowFailsAtEnd_RetriedInCleanup()
    {
        var t = SyntheticDrive.BlankCdr();
        t.On(c => c[0] == 0x1E && c[4] == 0, _ => FakeResponse.Check(4, 0x44, 0));

        var act = () => Burn(t);

        act.Should().Throw<BurnException>().Which.Code.Should().Be("DriveError");
        t.CallsOf(0x1E).Count(c => c.Cdb[4] == 0).Should().Be(2, "the tray stays marked locked until ALLOW succeeds");
        t.CallsOf(0x35).Should().ContainSingle("the lead-out flush is not repeated");
    }

    [Fact]
    public void Erase_UnitAttentionThenReady_Blanks()
    {
        var t = new FakeTransport();
        t.Once(c => c[0] == 0x00, FakeResponse.Check(6, 0x28, 0));
        var delays = new List<TimeSpan>();

        new QuickEraser { Delay = delays.Add }.QuickErase(t, CancellationToken.None);

        t.Opcodes.Should().Equal(0x00, 0x00, 0xA1);
        delays.Should().Equal(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public void Erase_ExclusiveAccessDenied_ThrowsBurnExceptionWithoutRelease()
    {
        var t = new FakeTransport { AcquireFailure = new IOException("drive in use") };

        var act = () => new QuickEraser().QuickErase(t, CancellationToken.None);

        var ex = act.Should().Throw<BurnException>().Which;
        ex.Code.Should().Be("ExclusiveAccessDenied");
        ex.Cause.Should().BeOfType<IOException>();
        t.Calls.Should().BeEmpty();
        t.Events.Should().NotContain("release");
    }

    [Fact]
    public void Erase_NoDisc_ThrowsMediumNotPresent()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(2, 0x3A, 0));

        var act = () => new QuickEraser().QuickErase(t, CancellationToken.None);

        act.Should().Throw<OpticalException>().Which.Sense.Should().Be(new MmcSense(2, 0x3A, 0));
        t.CallsOf(0xA1).Should().BeEmpty();
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public void Erase_SendsBlankMinimal()
    {
        var t = new FakeTransport();

        new QuickEraser().QuickErase(t, CancellationToken.None);

        var blank = t.CallsOf(0xA1).Single();
        blank.Cdb[0..2].Should().Equal(0xA1, 0x01);
        blank.Timeout.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(10));
        t.Events[0].Should().Be("acquire");
        t.Events[^1].Should().Be("release");
    }

    [Fact]
    public void Erase_DriveError_ReleasesAndThrows()
    {
        var t = new FakeTransport().On(0xA1, FakeResponse.Check(5, 0x30, 0x00));

        var act = () => new QuickEraser().QuickErase(t, CancellationToken.None);

        act.Should().Throw<OpticalException>().Which.Sense.Should().Be(new MmcSense(5, 0x30, 0));
        t.ExclusiveHeld.Should().BeFalse();
    }
}
