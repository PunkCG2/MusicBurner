using System.Buffers.Binary;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Verify;

public class DiscVerifierTests
{
    private static VerifyReport Run(VerifyDrive d, FakeTransport? t = null, CdTextBlock? text = null, ListProgress? p = null) =>
        new DiscVerifier().Verify(t ?? d.Transport(), d.Layout, new ArrayPcmImage(d.Pcm), text, p ?? new ListProgress(),
                                  CancellationToken.None);

    private static VerifyDrive Drive(int offset = 667, bool c2 = false, params int[] silentTracks)
    {
        var l = VerifyDrive.ThreeTracks();
        return new VerifyDrive(l, VerifyDrive.Image(l, 2, silentTracks)) { ReadOffset = offset, C2Feature = c2 };
    }

    private static CdTextBlock Text()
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

    private static byte[] Format5(ReadOnlySpan<byte> packs)
    {
        var r = new byte[4 + packs.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        packs.CopyTo(r.AsSpan(4));
        return r;
    }

    private static bool IsCdTextRead(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 5;

    [Fact]
    public void Verify_PerfectRead_AllTracksOk()
    {
        var p = new ListProgress();
        var r = Run(Drive(), p: p);

        r.Ok.Should().BeTrue();
        r.TocOk.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(667);
        r.CdText.Should().Be(CdTextVerify.Absent);
        r.Tracks.Select(x => x.Number).Should().Equal(1, 2, 3);
        r.Tracks.Should().OnlyContain(x => x.Ok && x.DifferingSectors == 0 && x.C2Errors == 0 && x.Crc32 != 0);
        p.Items.Should().OnlyContain(x => x.Phase == BurnPhase.Verifying);
        p.Items[^1].Fraction.Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1234)]
    [InlineData(2940)]
    public void Verify_OtherOffsets_Detected(int offset)
    {
        var r = Run(Drive(offset));

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(offset);
    }

    [Theory]
    [InlineData(667)]
    [InlineData(-667)]
    public void Verify_AudioFromLba0_OffsetDetectedAndEdgesExcluded(int offset)
    {
        var l = VerifyDrive.ThreeTracks();
        var d = new VerifyDrive(l, VerifyDrive.Image(l, 0)) { ReadOffset = offset };

        var r = Run(d);

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(offset);
    }

    [Fact]
    public void Verify_OneAlteredSector_ReportsTrackWithDifferingSectors1()
    {
        var d = Drive();
        d.AlteredSectors.Add(150);

        var r = Run(d);

        r.Ok.Should().BeFalse();
        r.TocOk.Should().BeTrue();
        r.Tracks.Select(x => x.DifferingSectors).Should().Equal(0, 1, 0);
        r.Tracks.Select(x => x.Ok).Should().Equal(true, false, true);
    }

    [Fact]
    public void Verify_CrcDiffersOnlyForAlteredTrack()
    {
        var clean = Run(Drive());
        var d = Drive();
        d.AlteredSectors.Add(250);

        var r = Run(d);

        r.Tracks[0].Crc32.Should().Be(clean.Tracks[0].Crc32);
        r.Tracks[1].Crc32.Should().Be(clean.Tracks[1].Crc32);
        r.Tracks[2].Crc32.Should().NotBe(clean.Tracks[2].Crc32);
    }

    [Fact]
    public void Verify_UnreadableSector_CountsAsDiffering()
    {
        var d = Drive();
        d.UnreadableSectors.Add(120);

        var r = Run(d);

        r.Ok.Should().BeFalse();
        r.Tracks[1].DifferingSectors.Should().BeInRange(1, 2, "the unreadable sector holds parts of two expected sectors");
        r.Tracks[0].DifferingSectors.Should().Be(0);
        r.Tracks[2].DifferingSectors.Should().Be(0);
    }

    [Fact]
    public void Verify_C2Flags_CountedPerTrack()
    {
        var d = Drive(c2: true);
        d.C2Sectors.UnionWith([10, 150, 160]);
        var t = d.Transport();

        var r = Run(d, t);

        r.Tracks.Select(x => x.C2Errors).Should().Equal(1, 2, 0);
        r.Tracks.Should().OnlyContain(x => x.DifferingSectors == 0);
        t.CallsOf(0xBE).Should().Contain(c => c.Cdb[9] == 0x12, "READ CD with user data and C2 error flags");
    }

    [Fact]
    public void Verify_NoC2Feature_ReadsWithoutC2()
    {
        var d = Drive(c2: false);
        d.C2Sectors.Add(10);
        var t = d.Transport();

        var r = Run(d, t);

        t.CallsOf(0xBE).Should().OnlyContain(c => c.Cdb[9] == 0x10);
        r.Tracks.Should().OnlyContain(x => x.C2Errors == 0);
    }

    [Fact]
    public void Verify_SilentTrack_CheckedAsSilenceWithoutOffset()
    {
        // Whole disc silent: no anchor, so no offset is computed; every track is compared as silence.
        var l = VerifyDrive.ThreeTracks();
        var d = new VerifyDrive(l, new byte[(l.LeadOutLba + 150) * VerifyDrive.Spf * 4]) { ReadOffset = 667 };

        var r = Run(d);

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(0);
        r.Tracks.Should().OnlyContain(x => x.Ok);
    }

    [Fact]
    public void Verify_SilentTrackBetweenAudio_OffsetFromAudioAndNoiseInSilenceDetected()
    {
        var d = Drive(667, false, 1);
        var clean = Run(d);
        clean.Ok.Should().BeTrue();
        clean.ReadOffsetSamples.Should().Be(667, "the anchor skips the silent first track");

        d.AlteredSectors.Add(50);
        var r = Run(d);

        r.Tracks.Select(x => x.DifferingSectors).Should().Equal(1, 0, 0);
    }

    [Fact]
    public void Verify_CdTextUnreadable_NotVerifiableNotError()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Check(5, 0x24, 0));

        var r = Run(d, t, Text());

        r.CdText.Should().Be(CdTextVerify.NotVerifiable);
        r.Ok.Should().BeTrue();
    }

    [Fact]
    public void Verify_CdTextInvalidCommand_NotVerifiable()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Check(5, 0x20, 0));

        Run(d, t, Text()).CdText.Should().Be(CdTextVerify.NotVerifiable);
    }

    [Fact]
    public void Verify_CdTextMatches_Ok()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(text.Packs.Span)));

        var r = Run(d, t, text);

        r.CdText.Should().Be(CdTextVerify.Ok);
        r.Ok.Should().BeTrue();
    }

    [Fact]
    public void Verify_CdTextDiffers_Mismatch()
    {
        var text = Text();
        var other = Text().Packs.ToArray();
        other[5] ^= 0x01; // changes a title character…
        CdTextCrc.Apply(other.AsSpan(0, 18)); // …with a valid CRC
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(other)));

        var r = Run(d, t, text);

        r.CdText.Should().Be(CdTextVerify.Mismatch);
        r.Ok.Should().BeFalse();
        r.CdTextDetail.Should().NotBeNull();
        r.CdTextDetail!.BadCrcPacks.Should().Be(0);
        r.CdTextDetail.ValidPacks.Should().Be(r.CdTextDetail.ExpectedPacks);
        r.CdTextDetail.Differences.Should().Equal("Title/0");
        r.CdTextDetail.Reads.Should().Be(1, "every pack came back valid: another read cannot change the result");
    }

    // The burned block with one pack's payload byte flipped and its CRC left stale (a bad pack read).
    private static byte[] WithBadCrc(CdTextBlock text, int pack)
    {
        var packs = text.Packs.ToArray();
        packs[(pack * CdTextEncoder.PackSize) + 5] ^= 0x01;
        return packs;
    }

    [Fact]
    public void Verify_CdTextOkOnFirstRead_OneRead()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(text.Packs.Span)));

        var r = Run(d, t, text);

        r.CdText.Should().Be(CdTextVerify.Ok);
        var c = r.CdTextDetail!;
        c.Reads.Should().Be(1);
        c.ExpectedPacks.Should().Be(text.Packs.Length / CdTextEncoder.PackSize);
        c.ValidPacks.Should().Be(c.ExpectedPacks);
        c.BadCrcPacks.Should().Be(0);
        c.Differences.Should().BeEmpty();
        t.Calls.Count(x => IsCdTextRead(x.Cdb)).Should().Be(1);
    }

    [Fact]
    public void Verify_CdTextBadCrcInFirstReadGoodInSecond_OkWithTwoReads()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(text.Packs.Span)));
        t.Once(IsCdTextRead, FakeResponse.Data(Format5(WithBadCrc(text, 0))));

        var r = Run(d, t, text);

        r.CdText.Should().Be(CdTextVerify.Ok);
        r.Ok.Should().BeTrue();
        r.CdTextDetail!.Reads.Should().Be(2);
        r.CdTextDetail.BadCrcPacks.Should().Be(0, "the pack came back valid in the second read");
        r.CdTextDetail.ValidPacks.Should().Be(r.CdTextDetail.ExpectedPacks);
        t.Calls.Count(x => IsCdTextRead(x.Cdb)).Should().Be(2);
    }

    [Fact]
    public void Verify_CdTextPersistentBadPack_MismatchWithBadCrcPackAndDifferences()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(WithBadCrc(text, 0))));
        var log = new List<string>();

        var r = RunWith(new DiscVerifier { Diagnostics = log.Add }, d, t, text);

        r.CdText.Should().Be(CdTextVerify.Mismatch);
        var c = r.CdTextDetail!;
        c.Reads.Should().Be(DiscVerifier.MaxCdTextReads);
        c.BadCrcPacks.Should().Be(1);
        c.ValidPacks.Should().Be(c.ExpectedPacks - 1);
        c.Differences.Should().NotBeEmpty().And.Contain("Title/0");
        log.Count(l => l.StartsWith("Verify: CD-Text read ", StringComparison.Ordinal)).Should().Be(3);
        log.Should().Contain(l => l.Contains("1 bad CRC", StringComparison.Ordinal) && l.Contains("seq 0", StringComparison.Ordinal));
        log.Should().Contain(l => l.StartsWith("Verify: CD-Text Mismatch after 3 read(s)", StringComparison.Ordinal)
                                  && l.Contains("Title/0", StringComparison.Ordinal));
        log.Should().NotContain(l => l.Contains("Noches", StringComparison.Ordinal), "only counts and keys are logged");
    }

    [Fact]
    public void Verify_CdTextRetryFails_EndsRetriesWithMismatch()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data(Format5(WithBadCrc(text, 0))));
        var reads = 0;
        t.ThrowWhen(c => IsCdTextRead(c.Cdb) && ++reads == 2, () => new OpticalException("MMC command 43h failed without sense data (timeout)."));

        var r = Run(d, t, text);

        r.CdText.Should().Be(CdTextVerify.Mismatch);
        r.CdTextDetail!.Reads.Should().Be(1);
        r.CdTextDetail.BadCrcPacks.Should().Be(1);
        t.Calls.Count(x => IsCdTextRead(x.Cdb)).Should().Be(2);
        r.Tracks.Should().OnlyContain(x => x.Ok);
    }

    [Fact]
    public void Verify_CdTextRetryLosesMedium_Throws()
    {
        var text = Text();
        var d = Drive();
        var t = d.Transport();
        var reads = 0;
        t.On(IsCdTextRead, _ => ++reads == 1 ? FakeResponse.Data(Format5(WithBadCrc(text, 0))) : FakeResponse.Check(2, 0x3A, 0));

        var act = () => Run(d, t, text);

        act.Should().Throw<MediumLostException>();
    }

    [Fact]
    public void Verify_NoCdTextBurned_AbsentWithoutReading()
    {
        var d = Drive();
        var t = d.Transport();

        var r = Run(d, t);

        r.CdText.Should().Be(CdTextVerify.Absent);
        t.Calls.Should().NotContain(c => IsCdTextRead(c.Cdb));
    }

    [Fact]
    public void Verify_TocMismatch_TocOkFalse()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0,
             _ => FakeResponse.Data(VerifyDrive.Toc(d.Layout, tr => tr.Number == 2 ? tr.Index1Lba + 1 : tr.Index1Lba)));

        var r = Run(d, t);

        r.TocOk.Should().BeFalse();
        r.Ok.Should().BeFalse();
        r.Tracks.Should().OnlyContain(x => x.Ok);
    }

    [Fact]
    public void Verify_TocWithADataTrack_TocOkFalse()
    {
        var d = Drive();
        var toc = VerifyDrive.Toc(d.Layout);
        toc[4 + 8 + 1] = 0x14; // track 2's ADR/control: data track
        var t = d.Transport();
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Data(toc));

        Run(d, t).TocOk.Should().BeFalse();
    }

    [Fact]
    public void Verify_TocLeadOutMismatch_TocOkFalse()
    {
        var d = Drive();
        var shorter = d.Layout with { LeadOutLba = 299 };
        var t = d.Transport();
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0, _ => FakeResponse.Data(VerifyDrive.Toc(shorter)));

        Run(d, t).TocOk.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, 65536, 24)]
    [InlineData(false, 65536, 27)]
    [InlineData(true, 32768, 12)]
    public void Verify_ReadChunks_NeverExceedMaxTransfer(bool c2, int max, int expectedChunk)
    {
        var d = Drive(c2: c2);
        var t = d.Transport();
        t.MaxTransferBytes = max;
        var sectorBytes = c2 ? 2646 : 2352;

        var r = Run(d, t);

        r.Ok.Should().BeTrue();
        var reads = t.CallsOf(0xBE);
        reads.Should().OnlyContain(c => c.DataInLength <= max);
        reads.Select(c => (c.Cdb[6] << 16) | (c.Cdb[7] << 8) | c.Cdb[8]).Max().Should().Be(expectedChunk);
        reads.Should().Contain(c => c.DataInLength == expectedChunk * sectorBytes);
    }

    [Fact]
    public void Verify_DoesNotTouchExclusiveAccess()
    {
        var d = Drive();
        var t = d.Transport();

        Run(d, t);

        t.Events.Should().NotContain(e => e == "acquire" || e == "release");
    }

    [Fact]
    public void Verify_Cancelled_Throws()
    {
        var d = Drive();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => new DiscVerifier().Verify(d.Transport(), d.Layout, new ArrayPcmImage(d.Pcm), null,
                                                  new ListProgress(), cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void Verify_SmallTransferLimit_OffsetWindowAlsoChunked()
    {
        var d = Drive(c2: true);
        var t = d.Transport();
        t.MaxTransferBytes = 4704;

        var r = Run(d, t);

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(667);
        t.CallsOf(0xBE).Should().OnlyContain(c => c.DataInLength <= 4704);
    }

    [Theory]
    [InlineData(0x24)]
    [InlineData(0x20)]
    [InlineData(0x26)]
    public void Verify_CdTextAnySenseKey5_NotVerifiable(byte asc)
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Check(5, asc, 0));

        var r = Run(d, t, Text());

        r.CdText.Should().Be(CdTextVerify.NotVerifiable);
        r.Ok.Should().BeTrue();
    }

    [Fact]
    public void Verify_CdTextOtherDriveError_NotVerifiableAndAudioStillVerified()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Check(3, 0x11, 0));

        var r = Run(d, t, Text());

        r.CdText.Should().Be(CdTextVerify.NotVerifiable);
        r.Tracks.Should().HaveCount(3).And.OnlyContain(x => x.Ok);
    }

    [Theory]
    [InlineData(true, CdTextVerify.Mismatch)]
    [InlineData(false, CdTextVerify.NotVerifiable)]
    public void Verify_CdTextHeaderOnlyReply_DependsOnCdTextReadFeature(bool feature, CdTextVerify expected)
    {
        var l = VerifyDrive.ThreeTracks();
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { ReadOffset = 667, CdTextReadFeature = feature };
        var t = d.Transport();
        t.On(IsCdTextRead, _ => FakeResponse.Data([0, 2, 0, 0]));

        Run(d, t, Text()).CdText.Should().Be(expected);
    }

    [Fact]
    public void Verify_AlteredAnchorSector_ReanchorsOnLaterTrack()
    {
        // The anchor (sample 1176) appears at read sample 509 with offset 667; read sector 1 holds the anchor block.
        var d = Drive();
        d.AlteredSectors.Add(1);

        var r = Run(d);

        r.ReadOffsetSamples.Should().Be(667);
        r.Tracks.Sum(x => x.DifferingSectors).Should().Be(1);
        r.Tracks[0].DifferingSectors.Should().Be(1);
    }

    [Theory]
    [InlineData((byte)2)]
    [InlineData((byte)4)]
    [InlineData((byte)0x0B)]
    public void Verify_ReadFailureSenseKeys_SectorUnreadableNotFatal(byte key)
    {
        var l = VerifyDrive.ThreeTracks();
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { ReadOffset = 667, UnreadableKey = key };
        d.UnreadableSectors.Add(250);

        var r = Run(d);

        r.Tracks[2].DifferingSectors.Should().BeInRange(1, 2);
        r.Tracks[0].Ok.Should().BeTrue();
        r.Tracks[1].Ok.Should().BeTrue();
    }

    [Fact]
    public void Verify_ShortTransfer_RetriesPerSectorAndFlagsShortSector()
    {
        var d = Drive();
        d.ShortSectors.Add(150);

        var r = Run(d);

        r.Tracks[1].DifferingSectors.Should().BeInRange(1, 2);
        r.Tracks[0].Ok.Should().BeTrue();
        r.Tracks[2].Ok.Should().BeTrue();
    }

    [Fact]
    public void Verify_C2Rejected_RetriedWithoutC2AndDisabled()
    {
        var l = VerifyDrive.ThreeTracks();
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { ReadOffset = 667, C2Feature = true, RejectC2 = true };
        var t = d.Transport();

        var r = Run(d, t);

        r.Ok.Should().BeTrue();
        t.CallsOf(0xBE).Count(c => c.Cdb[9] == 0x12).Should().Be(1, "C2 is disabled after the first rejection");
    }

    // ---- Stall on real hardware (GU90N, undecodable CD-R): every read after a seek took 5–70 s and returned concealed
    // garbage, so each offset anchor failed and the search seeked to every track before reporting any progress.

    private static bool IsReadCd(byte[] c) => c[0] == 0xBE;

    private static int Lba(FakeCall c) => BinaryPrimitives.ReadInt32BigEndian(c.Cdb.AsSpan(2));

    private static int Count(FakeCall c) => (c.Cdb[6] << 16) | (c.Cdb[7] << 8) | c.Cdb[8];

    // READ CDs that do not continue where the previous one ended (a seek on a real drive).
    private static int Seeks(FakeTransport t)
    {
        var seeks = 0;
        long next = -1;
        foreach (var c in t.CallsOf(0xBE))
        {
            if (Lba(c) != next)
            {
                seeks++;
            }

            next = Lba(c) + Count(c);
        }

        return seeks;
    }

    [Fact]
    public void Verify_GarbageDisc_OffsetSearchBoundedAndAllTracksFail()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { Garbage = true, C2Feature = true };
        var t = d.Transport();

        var r = Run(d, t);

        r.ReadOffsetSamples.Should().Be(0);
        r.Tracks.Should().HaveCount(8).And.OnlyContain(x => !x.Ok && x.DifferingSectors > 0 && x.C2Errors > 0);
        var anchorReads = t.CallsOf(0xBE).Count(c => (c.Cdb[9] & 0x02) == 0);
        anchorReads.Should().BeLessThanOrEqualTo(new DiscVerifier().MaxOffsetAnchors);
        Seeks(t).Should().BeLessThanOrEqualTo(new DiscVerifier().MaxOffsetAnchors + 1, "the compare pass is sequential");
    }

    [Fact]
    public void Verify_ProgressReportedForEveryReadCd()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { Garbage = true };
        var t = d.Transport();
        var p = new ListProgress();

        Run(d, t, p: p);

        p.Items.Count.Should().BeGreaterThanOrEqualTo(t.CallsOf(0xBE).Count + 1);
        p.Items.Select(x => x.Fraction).Should().BeInAscendingOrder();
        p.Items[^1].Fraction.Should().Be(1);
    }

    [Fact]
    public void Verify_IsolatedReadTimeout_ChunkUnreadableWithoutPerSectorRetries()
    {
        var d = Drive();
        var t = d.Transport();
        var timeouts = 0;
        t.ThrowWhen(c => c.Opcode == 0xBE && (c.Cdb[9] & 0x02) == 0 && Lba(c) == 0 && Count(c) > 1 && timeouts++ == 1,
                    Timeout);

        var r = Run(d, t);

        r.Tracks[0].Ok.Should().BeFalse();
        r.Tracks[1].Ok.Should().BeTrue();
        r.Tracks[2].Ok.Should().BeTrue();
        t.CallsOf(0xBE).Should().NotContain(c => Count(c) == 1, "a timed-out chunk is not re-read sector by sector");
    }

    private static OpticalException Timeout() =>
        new("MMC command BEh failed without sense data (HRESULT 0xC0AA020D).", null);

    [Fact]
    public void Verify_EveryReadFailsWithoutSense_AbortsWithDriveError()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        t.ThrowWhen(c => c.Opcode == 0xBE, Timeout);

        var act = () => Run(d, t);

        act.Should().Throw<OpticalException>().WithMessage("Drive error: 3 consecutive*");
        t.CallsOf(0xBE).Should().HaveCount(3);
    }

    [Fact]
    public void Verify_NoSenseFailuresSeparatedBySuccesses_NotAborted()
    {
        // Three timeouts (anchor read, then two compare chunks), each followed by a successful read.
        var d = Drive();
        var t = d.Transport();
        var bad = new HashSet<int> { 1, 3, 5 };
        var n = 0;
        t.ThrowWhen(c => c.Opcode == 0xBE && bad.Contains(++n), Timeout);

        var r = Run(d, t);

        r.Tracks.Should().Contain(x => !x.Ok);
        t.CallsOf(0xBE).Should().NotContain(c => Count(c) == 1, "timed-out chunks are not re-read sector by sector");
    }

    [Fact]
    public void Verify_EveryReadFailsSlowly_StallGuardThrows()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        var time = new ManualTime();
        t.On(IsReadCd, _ =>
        {
            time.Advance(TimeSpan.FromSeconds(60)); // MEDIUM ERROR after a long drive retry
            return FakeResponse.Check(3, 0x11, 0x00);
        });
        var v = new DiscVerifier { Time = time, StallTimeout = TimeSpan.FromMinutes(3) };

        var act = () => v.Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), CancellationToken.None);

        act.Should().Throw<OpticalException>().WithMessage("*stalled*");
        t.CallsOf(0xBE).Should().HaveCount(3);
    }

    [Fact]
    public void Verify_SlowSuccessesThenAFailedRead_NoStall()
    {
        // Longer than the stall timeout: the TOC/CD-Text/feature queries before the first READ CD, every successful
        // READ CD, and the work between reads (image decoding, progress consumers). Then the first compare chunk fails
        // once (MEDIUM ERROR, 30 s) and its per-sector retries succeed. Only time inside failed READ CDs counts.
        var d = Drive();
        var t = d.Transport();
        var time = new ManualTime();
        var failed = false;
        bool IsFailing(byte[] c) => IsReadCd(c) && BinaryPrimitives.ReadInt32BigEndian(c.AsSpan(2)) == 27 && c[8] > 1 && !failed;
        t.ThrowWhen(c =>
        {
            if (!IsFailing(c.Cdb))
            {
                time.Advance(TimeSpan.FromMinutes(4));
            }

            return false;
        }, () => new InvalidOperationException());
        t.On(IsFailing, _ =>
        {
            failed = true;
            time.Advance(TimeSpan.FromSeconds(30));
            return FakeResponse.Check(3, 0x11, 0x00);
        });
        var v = new DiscVerifier { Time = time, StallTimeout = TimeSpan.FromMinutes(3) };

        var r = v.Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new SlowProgress(time), CancellationToken.None);

        failed.Should().BeTrue();
        r.Ok.Should().BeTrue();
        t.CallsOf(0xBE).Should().Contain(c => Count(c) == 1, "the failed chunk was re-read sector by sector");
    }

    [Fact]
    public void Verify_FirstReadCdFails_ImageDecodeBeforeItNotCounted()
    {
        // Decoding the image (anchor scan) before the first READ CD is slow; the first READ CD then fails once.
        var d = Drive();
        var t = d.Transport();
        var time = new ManualTime();
        t.Once(IsReadCd, FakeResponse.Check(3, 0x11, 0x00));
        var v = new DiscVerifier { Time = time, StallTimeout = TimeSpan.FromMinutes(3) };

        var act = () => v.Verify(t, d.Layout, new SlowImage(new ArrayPcmImage(d.Pcm), time), null, new ListProgress(),
                                 CancellationToken.None);

        act.Should().NotThrow();
    }

    [Fact]
    public void Verify_GarbageDiscWithUnreadableAnchorWindow_SearchGivesUpEarlyAndCompletes()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { Garbage = true, C2Feature = true };
        foreach (var s in new long[] { 0, 1, 2, 3 })
        {
            d.UnreadableSectors.Add(s); // inside the first anchor window
        }

        var t = d.Transport();

        var r = Run(d, t);

        r.ReadOffsetSamples.Should().Be(0);
        r.Tracks.Should().OnlyContain(x => !x.Ok);
        r.Tracks[0].DifferingSectors.Should().Be(100);
        t.CallsOf(0xBE).Count(c => Count(c) > 1 && (c.Cdb[9] & 0x02) == 0 && Lba(c) != 0)
         .Should().BeLessThanOrEqualTo(new DiscVerifier().MaxOffsetAnchors - 1);
    }

    [Fact]
    public void Verify_OffsetSearch_VisibleWithinFirstTwoPercent()
    {
        // Garbage disc: each of the 3 anchors is one READ CD, then the compare pass.
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l)) { Garbage = true };
        var p = new ListProgress();

        Run(d, p: p);

        var search = p.Items.Skip(1).Take(3).Select(x => (int)Math.Floor(x.Fraction * 100)).ToList();
        search.Should().OnlyContain(x => x <= 2);
        search.Distinct().Count().Should().BeGreaterThan(1, "integer-percent dedup must still see the search move");
        p.Items.Select(x => x.Fraction).Should().BeInAscendingOrder();
        p.Items[^1].Fraction.Should().Be(1);
    }

    // ---------------------------------------------------------------- medium lost / not ready (real hardware)

    private static bool IsToc0(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 0;

    private static DiscVerifier Verifier(List<TimeSpan>? delays = null) =>
        new() { Delay = d => delays?.Add(d) };

    private static VerifyReport RunWith(DiscVerifier v, VerifyDrive d, FakeTransport t, CdTextBlock? text = null) =>
        v.Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), text, new ListProgress(), CancellationToken.None);

    /// <summary>After <paramref name="readCds"/> READ CDs, every command reports <paramref name="sense"/>.</summary>
    private static void LoseMediumAfter(FakeTransport t, int readCds, MmcSense sense)
    {
        var gone = false;
        var reads = 0;
        t.On(c =>
        {
            if (!gone && c[0] == 0xBE && ++reads > readCds)
            {
                gone = true;
            }

            return gone;
        }, _ => new FakeResponse(null, sense));
    }

    [Fact]
    public void Verify_DiscEjectedBeforeVerify_AbortsWithNoMediumWithoutReadingAudio()
    {
        // GU90N: right after the burn the disc was ejected; every command reported 02/3A/02.
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        t.On(_ => true, _ => FakeResponse.Check(2, 0x3A, 0x02));

        var act = () => RunWith(Verifier(), d, t, Text());

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("NoMedium");
        t.CallsOf(0xBE).Should().BeEmpty("no READ CD is issued once the TOC read says there is no medium");
    }

    [Fact]
    public void Verify_NoMediumDuringAudioPass_AbortsAtOnceWithoutPerSectorRetries()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        LoseMediumAfter(t, 4, new MmcSense(2, 0x3A, 0x02));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("NoMedium");
        t.CallsOf(0xBE).Should().HaveCount(5, "the first READ CD that reports no medium ends the verification");
    }

    [Fact]
    public void Verify_NoMediumOnPerSectorRetry_AbortsAtOnce()
    {
        // A MEDIUM ERROR chunk is retried per sector; the disc disappears during those retries.
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        var readCds = 0;
        t.On(c => c[0] == 0xBE && ++readCds >= 3,
             c => Count(c) > 1 ? FakeResponse.Check(3, 0x11, 0) : FakeResponse.Check(2, 0x3A, 0x00));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("NoMedium");
        t.CallsOf(0xBE).Count.Should().BeLessThanOrEqualTo(4);
    }

    [Theory]
    [InlineData((byte)0x28, (byte)0x00)] // UNIT ATTENTION, medium may have changed
    [InlineData((byte)0x29, (byte)0x00)] // UNIT ATTENTION, power on / reset
    [InlineData((byte)0x29, (byte)0x01)]
    public void Verify_MediumChangedOrReset_AbortsWithMediumChanged(byte asc, byte ascq)
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        LoseMediumAfter(t, 3, new MmcSense(6, asc, ascq));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("MediumChanged");
        t.CallsOf(0xBE).Should().HaveCount(4);
    }

    [Fact]
    public void Verify_MediumChangedOnTocRead_AbortsBeforeAudio()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsToc0, _ => FakeResponse.Check(6, 0x28, 0x00));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("MediumChanged");
        t.CallsOf(0xBE).Should().BeEmpty();
    }

    [Theory]
    [InlineData((byte)0x28)]
    [InlineData((byte)0x29)]
    public void Verify_SingleUnitAttentionOnFirstTocRead_TestUnitReadyThenRetried(byte asc)
    {
        // A single unit attention right after a reload is normal: it must not abort the verification.
        var d = Drive();
        var t = d.Transport();
        t.Once(IsToc0, FakeResponse.Check(6, asc, 0x00));

        var r = RunWith(Verifier(), d, t);

        r.Ok.Should().BeTrue();
        r.TocOk.Should().BeTrue();
        t.CallsOf(0x00).Should().ContainSingle("one TEST UNIT READY clears the unit attention");
        t.Calls.Count(c => IsToc0(c.Cdb)).Should().Be(2);
    }

    [Fact]
    public void Verify_NotReadyOnce_WaitsForReadyThenRetriesChunkAndPasses()
    {
        var d = Drive();
        var t = d.Transport();
        t.Once(IsReadCd, FakeResponse.Check(2, 0x04, 0x01)); // becoming ready
        t.Once(c => c[0] == 0x00, FakeResponse.Check(2, 0x04, 0x01));
        var delays = new List<TimeSpan>();

        var r = RunWith(Verifier(delays), d, t);

        r.Ok.Should().BeTrue("the chunk was read again once the drive was ready");
        delays.Should().ContainSingle("one TEST UNIT READY retry");
        t.CallsOf(0x00).Should().HaveCount(2);
        t.CallsOf(0xBE).Should().NotContain(c => Count(c) == 1, "a not-ready chunk is not re-read sector by sector");
    }

    [Fact]
    public void Verify_NotReadyBecomesNoMedium_AbortsWithNoMedium()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(IsReadCd, _ => FakeResponse.Check(2, 0x04, 0x01));
        t.On(c => c[0] == 0x00, _ => FakeResponse.Check(2, 0x3A, 0x01));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<MediumLostException>().Which.Code.Should().Be("NoMedium");
        t.CallsOf(0xBE).Should().ContainSingle();
    }

    [Fact]
    public void Verify_NotReadyForever_BoundedThenFails()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        t.On(IsReadCd, _ => FakeResponse.Check(2, 0x04, 0x01));
        t.On(c => c[0] == 0x00, _ => FakeResponse.Check(2, 0x04, 0x01));

        var act = () => RunWith(Verifier(), d, t);

        act.Should().Throw<OpticalException>();
        t.CallsOf(0xBE).Should().ContainSingle("a drive that never becomes ready is not hammered with READ CDs");
        t.CallsOf(0x00).Count.Should().BeLessThanOrEqualTo(MusicBurner.Optical.Mmc.ReadyWaiter.MaxAttempts);
    }

    [Fact]
    public void Verify_NotReadyAgainAfterRetry_ChunkUnreadableAndNoFalseOk()
    {
        var d = Drive();
        var t = d.Transport();
        t.On(c => c[0] == 0xBE && BinaryPrimitives.ReadInt32BigEndian(c.AsSpan(2)) == 0 && ((c[6] << 16) | (c[7] << 8) | c[8]) > 1,
             _ => FakeResponse.Check(2, 0x04, 0x01));

        var r = RunWith(Verifier(), d, t);

        r.Ok.Should().BeFalse("sectors that were never read are never reported as verified");
        r.Tracks[0].Ok.Should().BeFalse();
    }

    [Fact]
    public void Verify_CdTextRead_UsesLongTimeout()
    {
        var d = Drive();
        var t = d.Transport();

        RunWith(Verifier(), d, t, Text());

        t.Calls.Single(c => IsCdTextRead(c.Cdb)).Timeout.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Verify_CdTextReadTimesOutWithoutSense_NotVerifiableAndAudioVerifiedOnce()
    {
        var d = Drive();
        var t = d.Transport();
        t.ThrowWhen(c => IsCdTextRead(c.Cdb), () => new OpticalException("MMC command 43h failed without sense data (timeout)."));

        var r = RunWith(Verifier(), d, t, Text());

        r.CdText.Should().Be(CdTextVerify.NotVerifiable);
        r.Tracks.Should().OnlyContain(x => x.Ok);
        t.Calls.Count(c => IsCdTextRead(c.Cdb)).Should().Be(1, "the CD-Text read is not retried");
    }

    [Fact]
    public void Verify_SetsMaxReadSpeed_BeforeFirstReadCd()
    {
        var d = Drive(c2: true);
        var t = d.Transport();

        Run(d, t).Ok.Should().BeTrue();

        var speed = t.CallsOf(0xBB);
        speed.Should().ContainSingle();
        speed[0].Cdb.Length.Should().Be(12);
        BinaryPrimitives.ReadUInt16BigEndian(speed[0].Cdb.AsSpan(2)).Should().Be(0xFFFF, "read speed = maximum");
        BinaryPrimitives.ReadUInt16BigEndian(speed[0].Cdb.AsSpan(4)).Should().Be(0xFFFF, "write speed = maximum");
        speed[0].Index.Should().BeLessThan(t.CallsOf(0xBE)[0].Index, "the speed is set before the first READ CD");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Verify_SetCdSpeedFails_StillVerifies(bool withoutSense)
    {
        var d = Drive(c2: true);
        var t = d.Transport();
        if (withoutSense)
        {
            t.ThrowWhen(c => c.Opcode == 0xBB, () => new OpticalException("MMC command BBh failed without sense data (timeout)."));
        }
        else
        {
            t.On(0xBB, FakeResponse.Check(5, 0x24, 0x00));
        }

        var lines = new List<string>();
        var r = new DiscVerifier { Diagnostics = lines.Add }
            .Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), CancellationToken.None);

        r.Ok.Should().BeTrue();
        r.ReadOffsetSamples.Should().Be(667);
        t.CallsOf(0xBE).Should().NotBeEmpty();
        lines.Should().Contain(l => l.Contains("SET CD SPEED", StringComparison.Ordinal) && l.Contains("failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_Diagnostics_ReportsReadSpeedFromPage2A()
    {
        var d = Drive();
        var t = d.Transport();
        var page = new byte[8 + 32];
        BinaryPrimitives.WriteUInt16BigEndian(page, (ushort)(page.Length - 2));
        page[8] = 0x2A;
        page[9] = 30;
        BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(8 + 8), 7056);  // max 40x
        BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(8 + 14), 4234); // current 24x
        t.On(0x5A, page);

        var lines = new List<string>();
        new DiscVerifier { Diagnostics = lines.Add }
            .Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), CancellationToken.None)
            .Ok.Should().BeTrue();

        lines.Should().Contain(l => l.Contains("accepted", StringComparison.Ordinal));
        lines.Should().Contain(l => l.Contains("current 4234 kB/s (24x)", StringComparison.Ordinal)
                                    && l.Contains("max 7056 kB/s (40x)", StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_NoDiagnostics_DoesNotQueryPage2A()
    {
        var d = Drive();
        var t = d.Transport();

        Run(d, t).Ok.Should().BeTrue();

        t.CallsOf(0x5A).Should().BeEmpty();
    }

    private sealed class SlowImage(ArrayPcmImage inner, ManualTime time) : MusicBurner.Core.Audio.IPcmImage
    {
        public long TotalFrames => inner.TotalFrames;

        public int Read(long frameOffset, Span<byte> dest)
        {
            time.Advance(TimeSpan.FromMinutes(4));
            return inner.Read(frameOffset, dest);
        }
    }

    private sealed class SlowProgress(ManualTime time) : IProgress<BurnProgress>
    {
        public void Report(BurnProgress value) => time.Advance(TimeSpan.FromMinutes(4));
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan d) => _ticks += d.Ticks;
    }
}
