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
                    () => new OpticalException("MMC command BEh failed without sense data (HRESULT 0xC0AA020D).", null));

        var r = Run(d, t);

        r.Tracks[0].Ok.Should().BeFalse();
        r.Tracks[1].Ok.Should().BeTrue();
        r.Tracks[2].Ok.Should().BeTrue();
        t.CallsOf(0xBE).Should().NotContain(c => Count(c) == 1, "a timed-out chunk is not re-read sector by sector");
    }

    [Fact]
    public void Verify_EveryReadTimesOut_StallGuardThrows()
    {
        var l = VerifyDrive.Tracks(8);
        var d = new VerifyDrive(l, VerifyDrive.Image(l));
        var t = d.Transport();
        var time = new ManualTime();
        t.ThrowWhen(c => c.Opcode == 0xBE, () =>
        {
            time.Advance(TimeSpan.FromSeconds(60));
            return new OpticalException("MMC command BEh failed without sense data (HRESULT 0xC0AA020D).", null);
        });
        var v = new DiscVerifier { Time = time, StallTimeout = TimeSpan.FromMinutes(3) };

        var act = () => v.Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), CancellationToken.None);

        act.Should().Throw<OpticalException>().WithMessage("*stalled*");
        t.CallsOf(0xBE).Count.Should().BeLessThanOrEqualTo(5);
    }

    [Fact]
    public void Verify_SlowButSuccessfulReads_NoStall()
    {
        var d = Drive();
        var t = d.Transport();
        var time = new ManualTime();
        t.ThrowWhen(c =>
        {
            if (c.Opcode == 0xBE)
            {
                time.Advance(TimeSpan.FromMinutes(2)); // each read is slow but succeeds
            }

            return false;
        }, () => new InvalidOperationException());
        var v = new DiscVerifier { Time = time, StallTimeout = TimeSpan.FromMinutes(3) };

        v.Verify(t, d.Layout, new ArrayPcmImage(d.Pcm), null, new ListProgress(), CancellationToken.None).Ok.Should().BeTrue();
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan d) => _ticks += d.Ticks;
    }
}
