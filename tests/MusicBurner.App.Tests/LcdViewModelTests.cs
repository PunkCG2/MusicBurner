using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Optical;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.Tests;

public sealed class LcdViewModelTests : IDisposable
{
    private const long Sectors57m10s = ((57 * 60) + 10) * 75;
    private static readonly MediaInfo Blank80 = FakeMediaInfo.BlankCdR80;

    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly LcdViewModel _lcd;

    public LcdViewModelTests()
    {
        Localizer.Instance.Language = "en";
        _lcd = new LcdViewModel(new AppSettings(CultureInfo.InvariantCulture)) { DriveName = "F: GU90N" };
    }

    public void Dispose() => Localizer.Instance.Language = _previousLanguage;

    [Fact]
    public void Lcd_NoMedia_StateNoDisc_CapacityAssumed80()
    {
        _lcd.Update(null, 0, 0, 0, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.NoDisc);
        _lcd.TimeText.Should().Be("0:00 / 80:00");
        _lcd.CapacityMinutes.Should().Be(80);
        _lcd.IsInactive.Should().BeTrue();
        _lcd.CanRecord.Should().BeFalse();
        _lcd.StateText.Should().Be("NO DISC");

        _lcd.Update(Blank80 with { Kind = MediaKind.None, State = MediaState.None }, 0, 0, 0, 3, TimeSpan.Zero);
        _lcd.State.Should().Be(LcdState.NoDisc);
    }

    [Fact]
    public void Lcd_UsedOverCapacity_StateOver_TextPlusMmSs()
    {
        const long used = ((82 * 60) + 11) * 75; // 82:11 on a 79:57 disc

        _lcd.Update(Blank80, used, 41, 14, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.Over);
        _lcd.StateText.Should().Be("OVER +2:14");
        _lcd.AlertLine.Should().StartWith("OVER +2:14");
        _lcd.TimeText.Should().Be("82:11 / 79:57");
        _lcd.FillFraction.Should().Be(1);
        _lcd.IsOver.Should().BeTrue();
        _lcd.CanRecord.Should().BeFalse();
    }

    [Fact]
    public void Lcd_CdTextOver100_StateCdTextOver()
    {
        _lcd.Update(Blank80, Sectors57m10s, 100.4, 12, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.CdTextOver);
        _lcd.StateText.Should().Be("CD-TEXT OVER");
        _lcd.CanRecord.Should().BeFalse();

        _lcd.Update(Blank80, Sectors57m10s, 100, 12, 3, TimeSpan.Zero);
        _lcd.State.Should().Be(LcdState.Ready);
    }

    [Fact]
    public void Lcd_TimeText_Format()
    {
        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.FromSeconds(485));

        _lcd.TimeText.Should().Be("57:10 / 79:57");
        _lcd.UsedText.Should().Be("57:10");
        _lcd.CapacityText.Should().Be("79:57");
        _lcd.State.Should().Be(LcdState.Ready);
        _lcd.CanRecord.Should().BeTrue();
        _lcd.FillFraction.Should().BeApproximately(Sectors57m10s / 359_843.0, 1e-12);
    }

    [Fact]
    public void Lcd_Lines_MatchMockup()
    {
        _lcd.Album = "Noches de ruta";
        _lcd.Artist = "Los Faros";
        _lcd.SpeedX = 16;
        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.FromSeconds(485));

        _lcd.StatusLine.Should().Be("F: GU90N · CD-R · CD-TEXT ON · 16x");
        _lcd.AlbumLine.Should().Be("NOCHES DE RUTA — LOS FAROS");
        _lcd.BottomLine.Should().Be("CD-TEXT 41% · 12 TRACKS · INITIAL PAUSE 3s · FREE 22:47 · EST. TIME 8:05");
        _lcd.HasAlert.Should().BeFalse();

        Localizer.Instance.Language = "es";
        _lcd.BottomLine.Should().Be("CD-TEXT 41% · 12 PISTAS · PAUSA INICIAL 3s · LIBRE 22:47 · TIEMPO EST. 8:05");
    }

    [Theory]
    [InlineData(MediaKind.CdRw, MediaState.Closed, LcdState.EraseRw)]
    [InlineData(MediaKind.CdRw, MediaState.Blank, LcdState.Ready)]
    [InlineData(MediaKind.CdR, MediaState.Closed, LcdState.Unusable)]
    [InlineData(MediaKind.CdR, MediaState.Appendable, LcdState.Unusable)]
    [InlineData(MediaKind.Other, MediaState.Blank, LcdState.Unusable)]
    public void Lcd_MediumStates(MediaKind kind, MediaState state, LcdState expected)
    {
        _lcd.Update(Blank80 with { Kind = kind, State = state }, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(expected);
    }

    [Fact]
    public void Lcd_UsedCdRw_Fits_RecEnabled()
    {
        _lcd.Update(Blank80 with { Kind = MediaKind.CdRw, State = MediaState.Closed }, Sectors57m10s, 41, 12, 3,
                    TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.EraseRw);
        _lcd.CanRecord.Should().BeTrue("REC runs the erase confirmation, the erase and the burn");
    }

    [Fact]
    public void Lcd_UsedCdRw_OverCapacityOrCdTextOver_RecDisabled()
    {
        var used = Blank80 with { Kind = MediaKind.CdRw, State = MediaState.Appendable };

        _lcd.Update(used, ((82 * 60) + 11) * 75, 41, 12, 3, TimeSpan.Zero);
        _lcd.State.Should().Be(LcdState.Over);
        _lcd.CanRecord.Should().BeFalse();

        _lcd.Update(used, Sectors57m10s, 100.5, 12, 3, TimeSpan.Zero);
        _lcd.State.Should().Be(LcdState.CdTextOver);
        _lcd.CanRecord.Should().BeFalse();

        _lcd.Update(used with { LastLeadOutLba = 0 }, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);
        _lcd.State.Should().Be(LcdState.EraseRw);
        _lcd.CanRecord.Should().BeFalse("the capacity is unknown: it must be known before erasing");

        _lcd.Update(used, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);
        _lcd.CanRecord.Should().BeTrue();
    }

    [Fact]
    public void Lcd_ClosedAudioCdRom_ShowsClosedDiscWithTocLength()
    {
        var closed = new MediaInfo(MediaKind.CdRom, MediaState.Closed, 0, 0, [], false, true, true,
                                   TocLeadOutLba: ((31 * 60) + 33) * 75);

        _lcd.Update(closed, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.ClosedDisc);
        _lcd.StateText.Should().Be("CLOSED DISC · 31:33");
        _lcd.CanRecord.Should().BeFalse();
        _lcd.StatusLine.Should().NotContain("UNKNOWN");

        Localizer.Instance.Language = "es";
        _lcd.StateText.Should().Be("DISCO CERRADO · 31:33");
    }

    [Fact]
    public void Lcd_ClosedCdrWithAudioToc_ShowsClosedDisc()
    {
        _lcd.Update(Blank80 with { State = MediaState.Closed, TocLeadOutLba = 141_975 }, 0, 0, 0, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.ClosedDisc);
        _lcd.StateText.Should().Be("CLOSED DISC · 31:33");
        _lcd.StatusLine.Should().Contain("CD-R");
    }

    [Fact]
    public void Lcd_OperationDisablesRecord()
    {
        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);
        _lcd.CanRecord.Should().BeTrue();

        _lcd.ShowRec(0.1, 16);
        _lcd.CanRecord.Should().BeFalse();

        _lcd.EndOperation();
        _lcd.CanRecord.Should().BeTrue();
    }

    [Fact]
    public void Lcd_MiniCd_UsesMiniLabelAndScale()
    {
        _lcd.Update(Blank80 with { LastLeadOutLba = 24 * 60 * 75 }, 0, 0, 0, 3, TimeSpan.Zero);

        _lcd.CapacityMinutes.Should().Be(24);
        _lcd.StatusLine.Should().Contain("MINI CD-R");
    }

    [Fact]
    public void Lcd_Operations_ShowAndEnd()
    {
        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);

        _lcd.ShowRec(0.425, 16);
        _lcd.State.Should().Be(LcdState.Rec);
        _lcd.StateText.Should().Be("REC 42% · 16x");

        _lcd.ShowVerify(0.5);
        _lcd.StateText.Should().Be("VERIFY 50%");
        _lcd.ShowVerifyResult(0);
        _lcd.State.Should().Be(LcdState.VerifyOk);
        _lcd.ShowVerifyResult(3);
        _lcd.StateText.Should().Be("VERIFY ERR 3");
        _lcd.ShowVerifyResult(0, sampled: true);
        _lcd.State.Should().Be(LcdState.VerifyOk);
        _lcd.StateText.Should().Be("VERIFY OK (QUICK)");
        _lcd.ShowVerifyResult(0, cdTextNotVerifiable: true, sampled: true);
        _lcd.StateText.Should().Be("VERIFY OK (QUICK) · CD-TEXT N/V");
        _lcd.ShowVerifyResult(2, sampled: true);
        _lcd.StateText.Should().Be("VERIFY ERR 2");
        _lcd.ShowInsertDisc(2, 3);
        _lcd.StateText.Should().Be("INSERT DISC 2/3");
        _lcd.ShowCloseTray();
        _lcd.State.Should().Be(LcdState.CloseTray);

        _lcd.EndOperation();
        _lcd.State.Should().Be(LcdState.Ready);
        _lcd.HasAlert.Should().BeFalse();
    }

    [Fact]
    public void Lcd_UpdateDuringOperation_KeepsOperationUntilEnd()
    {
        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);
        _lcd.ShowRec(0.5, 16);

        _lcd.Update(Blank80, Sectors57m10s, 41, 12, 3, TimeSpan.Zero);

        _lcd.State.Should().Be(LcdState.Rec);
        _lcd.StateText.Should().Be("REC 50% · 16x");
        _lcd.EndOperation();
        _lcd.State.Should().Be(LcdState.Ready);
    }

    [Fact]
    public void Lcd_OneTrack_Singular()
    {
        _lcd.Update(Blank80, 300 * 75, 5, 1, 3, TimeSpan.Zero);
        _lcd.BottomLine.Should().Contain("· 1 TRACK ·");

        Localizer.Instance.Language = "es";
        _lcd.BottomLine.Should().Contain("· 1 PISTA ·");
    }

    [Fact]
    public void Lcd_Copies_FieldClampedTo1_99()
    {
        _lcd.Copies.Should().Be(1, "settings default");
        _lcd.CopiesText.Should().Be("COPIES 01");

        _lcd.DecrementCopies();
        _lcd.Copies.Should().Be(1, "never below one copy");

        _lcd.IncrementCopies();
        _lcd.IncrementCopies();
        _lcd.CopiesText.Should().Be("COPIES 03");

        _lcd.Copies = 150;
        _lcd.Copies.Should().Be(99);
        _lcd.IncrementCopies();
        _lcd.Copies.Should().Be(99, "never above 99 copies");
        _lcd.Copies = -4;
        _lcd.Copies.Should().Be(1);

        Localizer.Instance.Language = "es";
        _lcd.CopiesText.Should().Be("COPIAS 01");
    }

    [Fact]
    public void Lcd_Copies_LockedDuringOperation_ShowsCurrentCopy()
    {
        _lcd.Copies = 3;
        _lcd.IsOperationActive.Should().BeFalse("idle: no spinning CD");
        _lcd.CanEditCopies.Should().BeTrue();

        _lcd.IsOperationActive = true;
        _lcd.CanEditCopies.Should().BeFalse();
        _lcd.IncrementCopies();
        _lcd.DecrementCopies();
        _lcd.Copies.Should().Be(3, "the field is locked while a disc operation runs");
        _lcd.CopiesText.Should().Be("COPIES 03", "until the run reports its first copy");

        _lcd.ShowCopy(1, 3);
        _lcd.CopiesText.Should().Be("COPY 1/3");
        _lcd.ShowCopy(2, 3);
        _lcd.CopiesText.Should().Be("COPY 2/3");
        Localizer.Instance.Language = "es";
        _lcd.CopiesText.Should().Be("COPIA 2/3");
        Localizer.Instance.Language = "en";

        _lcd.IsOperationActive = false;
        _lcd.CanEditCopies.Should().BeTrue();
        _lcd.CopiesText.Should().Be("COPIES 03");
    }

    [Fact]
    public void Lcd_DiscSpins_OnlyWhileTheDriveWorks()
    {
        _lcd.IsDiscSpinning.Should().BeFalse("idle");
        _lcd.IsOperationActive = true;
        _lcd.ShowRec(0.5, 16);
        _lcd.IsDiscSpinning.Should().BeTrue();
        _lcd.ShowVerify(0.2);
        _lcd.IsDiscSpinning.Should().BeTrue();

        _lcd.ShowVerifyResult(3);
        _lcd.IsDiscSpinning.Should().BeFalse("VERIFY ERR: waiting for the user's answer");
        _lcd.ShowInsertDisc(2, 3);
        _lcd.IsDiscSpinning.Should().BeFalse("waiting for the next disc");
        _lcd.ShowCloseTray();
        _lcd.IsDiscSpinning.Should().BeFalse();
        _lcd.ShowErasing();
        _lcd.IsDiscSpinning.Should().BeTrue();

        _lcd.IsOperationActive = false;
        _lcd.IsDiscSpinning.Should().BeFalse();
    }

    [Fact]
    public void Lcd_SingleCopyRun_KeepsCopiesText()
    {
        _lcd.IsOperationActive = true;
        _lcd.ShowCopy(1, 1);
        _lcd.CopiesText.Should().Be("COPIES 01", "COPY n/N only for runs of several copies");
    }

    [Fact]
    public void Lcd_PercentScale_DuringBurnAndVerify_MinutesWhenIdle()
    {
        _lcd.Update(Blank80, Sectors57m10s, 41, 14, 3, TimeSpan.Zero);
        _lcd.IsPercentScale.Should().BeFalse("idle: the ruler shows minutes");
        _lcd.FillFraction.Should().BeApproximately((double)Sectors57m10s / Blank80.LastLeadOutLba, 1e-9);

        _lcd.ShowRec(0.42, 16);
        _lcd.IsPercentScale.Should().BeTrue("burning: the ruler shows 0..100 %");
        _lcd.FillFraction.Should().Be(0.42);
        _lcd.IsVerifying.Should().BeFalse();

        _lcd.ShowVerify(0.25);
        _lcd.IsPercentScale.Should().BeTrue("verifying: the ruler shows 0..100 %");
        _lcd.FillFraction.Should().Be(0.25, "the fill is the progress of the verification, not of the whole run");
        _lcd.IsVerifying.Should().BeTrue();

        _lcd.ShowVerifyResult(0);
        _lcd.IsPercentScale.Should().BeTrue();
        _lcd.FillFraction.Should().Be(1);

        _lcd.EndOperation();
        _lcd.IsPercentScale.Should().BeFalse("back to minutes when the run ends");
        _lcd.IsVerifying.Should().BeFalse();
        _lcd.FillFraction.Should().BeApproximately((double)Sectors57m10s / Blank80.LastLeadOutLba, 1e-9);
    }

    [Fact]
    public void Lcd_PercentScale_RaisesPropertyChanged()
    {
        var changed = new List<string?>();
        _lcd.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _lcd.ShowVerify(0.1);
        _lcd.EndOperation();

        changed.Count(n => n == nameof(LcdViewModel.IsPercentScale)).Should().Be(2);
        changed.Should().Contain(nameof(LcdViewModel.IsVerifying));
    }

    [Fact]
    public async Task Rip_face_shows_track_pass_and_summary()
    {
        var root = Path.Combine(Path.GetTempPath(), "mb-lcd-rip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "exe"));
        try
        {
            var settings = new AppSettings(CultureInfo.InvariantCulture) { RipFolder = Path.Combine(root, "Music"), EjectWhenDone = false };
            var engine = new FakeRipEngine
            {
                // Two audio tracks: 2:00 + 2:00.
                NextInfo = new RipDiscInfo(new DiscToc([new TocTrack(1, 0, true, 9000), new TocTrack(2, 9000, true, 18000)], 18000),
                                           "VENDOR PRODUCT", "1.00", "VENDOR|PRODUCT"),
            };
            using var rip = NoUiContext.Create(() => new RipViewModel(engine, new FakeReleaseLookup(), settings,
                new RipLogFolder(Path.Combine(root, "exe"), Path.Combine(root, "appdata")),
                () => Task.FromResult<IDisposable>(new NoScope()), Localizer.Instance, _ => { }, freeSpace: _ => long.MaxValue));

            _lcd.RipFace = rip;
            _lcd.IsRipFace = true;
            _lcd.RipFace.Should().BeSameAs(rip);

            rip.LcdStatusText.Should().Be("NO DISC");
            rip.LcdTrackText.Should().Be("--");

            await rip.EnterAsync();
            rip.AlbumArtist = "Los Faros";

            rip.LcdStatusText.Should().Be("RIP · TRACK");
            rip.LcdDiscText.Should().Be("DISC 4:00 · 2 TRACKS");
            rip.LcdPassText.Should().BeEmpty();
            rip.IsLcdReading.Should().BeFalse();
            rip.LcdTitleLine.Should().Be("LOS FAROS");

            var gate = new TaskCompletionSource();
            IProgress<RipProgress>? ticks = null;
            engine.Rip = async (job, progress, _) =>
            {
                ticks = progress;
                progress!.Report(new RipProgress(2, RipTrackState.Reading2, 0.62, 0.81, TimeSpan.FromSeconds(700)));
                await gate.Task;
                return FakeRipEngine.AllMatched(job);
            };
            var run = rip.RipCommand.ExecuteAsync(null);

            rip.LcdTrackText.Should().Be("02");
            rip.LcdPassText.Should().Be("READ 2/2 · 62%");
            rip.IsLcdReading.Should().BeTrue("the ● shows while the drive reads");
            rip.LcdTitleLine.Should().Be("Los Faros — Track 02");
            rip.LcdEtaText.Should().Be("ETA 11:40");
            rip.DiscFraction.Should().BeApproximately(0.81, 1e-9);

            // The next tick of the same track: only the fractions move, and the LCD follows.
            var raised = new List<string?>();
            rip.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            ticks!.Report(new RipProgress(2, RipTrackState.Reading2, 0.70, 0.85, TimeSpan.FromSeconds(650)));
            rip.LcdPassText.Should().Be("READ 2/2 · 70%");
            raised.Should().Contain(nameof(RipViewModel.LcdPassText)).And.Contain(nameof(RipViewModel.IsLcdReading));

            engine.Rip = null;
            gate.SetResult();
            await run;

            rip.LcdTitleLine.Should().Be("RIP OK · 2/2");
            rip.LcdPassText.Should().BeEmpty();
            rip.IsLcdReading.Should().BeFalse();
            rip.LcdTrackText.Should().Be("--");
            rip.LcdEtaText.Should().BeEmpty();

            Localizer.Instance.Language = "es";
            rip.LcdStatusText.Should().Be("RIP · PISTA");
            Localizer.Instance.Language = "en";

            engine.NextInfo = engine.NextInfo with { Toc = new DiscToc([new TocTrack(1, 0, false, 9000)], 9000) };
            await rip.OnMediaChangedAsync();
            rip.LcdStatusText.Should().Be("NOT AN AUDIO CD");
            rip.LcdDiscText.Should().BeEmpty();
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed class NoScope : IDisposable
    {
        public void Dispose() { }
    }
}
