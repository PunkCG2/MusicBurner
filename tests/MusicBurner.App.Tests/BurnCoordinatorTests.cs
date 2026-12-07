using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.App.Views;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Verify;

namespace MusicBurner.App.Tests;

/// <summary>REC orchestration with every drive, image and UI seam simulated (Task 17).</summary>
public sealed class BurnCoordinatorTests : IDisposable
{
    private static readonly DriveId Drive = new("demo-f", "F: GU90N");
    private readonly string _previousLanguage = Localizer.Instance.Language;
    // Eject-when-done off: the eject counts of the tests below are those of the run itself.
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture) { Verify = false, EjectWhenDone = false };
    private readonly MutableMedia _media = new();
    private readonly TestWatcher _watcher = new();
    private readonly RecordingBurner _burner = new();
    private readonly HookEraser _eraser = new();
    private readonly RecordingVerifier _verifier = new();
    private readonly FakeImageFactory _images = new();
    private readonly FakeDiscHandling _handling = new();
    private readonly DriveFlags _flags;
    private readonly RecordingPrompts _prompts = new();
    private readonly ListProgress _ui = new();

    public BurnCoordinatorTests()
    {
        Localizer.Instance.Language = "en";
        _flags = new DriveFlags(_settings, () => _saves++);
        _handling.OnEject = () => _media.Ejected = true;
    }

    private int _saves;

    public void Dispose() => Localizer.Instance.Language = _previousLanguage;

    private Func<TimeSpan, CancellationToken, Task> _delay = (_, _) => Task.CompletedTask;

    private BurnCoordinator Create(DriveMonitor? monitor = null) =>
        new(new DriveMediaSource(_watcher, _media) { Flags = _flags }, _burner, _eraser, _verifier, _images, _handling, _flags, monitor)
        {
            FileExists = _ => true,
            Delay = (t, ct) => _delay(t, ct),
        };

    /// <summary>A project of <paramref name="tracks"/> tracks of <paramref name="seconds"/> seconds each.</summary>
    private static BurnProject Project(int tracks = 3, double seconds = 240, string? titlePrefix = null)
    {
        var p = new BurnProject { InitialSilenceSectors = 225 };
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        p.Disc.Values[CdTextField.Performer] = "Los Faros";
        for (var i = 0; i < tracks; i++)
        {
            var t = new TrackItem { SourcePath = $@"C:\music\{i + 1:00}.flac", SourceFrames = (long)(seconds * 44100) };
            t.Own[CdTextField.Title] = (titlePrefix ?? "Track ") + (i + 1).ToString(CultureInfo.InvariantCulture);
            p.Tracks.Add(t);
        }

        return p;
    }

    private Task<BurnOutcome> RunAsync(BurnProject p, BurnCoordinator? c = null, CancellationToken ct = default) =>
        (c ?? Create()).RunAsync(p, _settings, _ui, ct, _prompts);

    // ---------------------------------------------------------------- brief tests

    [Fact]
    public async Task Rec_RevalidatesMediaAtPress()
    {
        // The window saw an 80-min blank CD-R; a Mini CD (21 min) is in the drive when REC is pressed.
        _media.Current = FakeMediaInfo.BlankCdR80 with { LastLeadOutLba = 21 * 60 * 75 };

        var outcome = await RunAsync(Project(tracks: 15, seconds: 240));

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be("OverCapacity");
        _burner.Calls.Should().Be(0);
        _images.Built.Should().BeEmpty();
    }

    [Fact]
    public async Task Rec_RevalidatesMediaAtPress_FromStaleWindow()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var store = new SettingsStore(Path.GetTempPath(), Path.GetTempPath());
        var tracks = new TrackListViewModel(Project(tracks: 15, seconds: 240), _settings);
        var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, _watcher, new LcdViewModel(_settings),
            new ActionBarViewModel(_settings), ProjectSummary.Empty, _media, tracks, burner: Create()));
        await vm.RefreshMediaAsync();
        vm.ActionBar.CanRecord.Should().BeTrue("the window still shows the 80-min disc");

        _media.Current = FakeMediaInfo.BlankCdR80 with { LastLeadOutLba = 21 * 60 * 75 };
        var outcome = await vm.RecAsync(_prompts);

        outcome!.Code.Should().Be("OverCapacity");
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_InsufficientTempSpace_BlocksBeforeWriting()
    {
        var p = Project();
        _images.Available = _images.RequiredBytes(DiscLayoutBuilder.Build(p)) - 1;

        var outcome = await RunAsync(p);

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be("InsufficientTempSpace");
        _images.Built.Should().BeEmpty("nothing is built");
        _burner.Calls.Should().Be(0, "nothing is written");
        BurnMessages.Describe(outcome).Should().Contain("temporary folder");
    }

    [Fact]
    public async Task Burn_Failure_DeletesTempImage()
    {
        _burner.Throw = new BurnException("TransportError", "device removed");

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("TransportError");
        outcome.Detail.Should().Be("device removed");
        _images.Built.Should().ContainSingle().Which.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Burn_Cancel_DeletesTempImage()
    {
        using var cts = new CancellationTokenSource();
        _burner.OnBurn = () =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
        };

        var outcome = await RunAsync(Project(), ct: cts.Token);

        outcome.Result.Should().Be(BurnResult.Cancelled);
        _images.Built.Should().ContainSingle().Which.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Burn_Success_DeletesTempImage()
    {
        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(1);
        _images.Built.Should().ContainSingle().Which.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Burn_CdTextOver100_Blocked()
    {
        var p = Project(tracks: 20, seconds: 120, titlePrefix: new string('x', 200));
        CdTextUsage.Percent(p, new CdTextOptions()).Should().BeGreaterThan(100);

        var outcome = await RunAsync(p);

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be("CdTextOver");
        _burner.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData(100, 5.0, "TooManyTracks", null)]
    [InlineData(3, 2.0, "TrackTooShort", "2")]
    public async Task Burn_TooManyTracksOrShortTrack_Blocked(int tracks, double seconds, string code, string? detail)
    {
        var outcome = await RunAsync(Project(tracks, seconds));

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be(code);
        outcome.Detail.Should().Be(detail);
        _burner.Calls.Should().Be(0);
        _images.Built.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_NotCdTextCapable_BurnsWithoutCdTextAfterWarning()
    {
        _media.Current = FakeMediaInfo.BlankCdR80 with { CdTextCapable = false };
        _prompts.NoCdTextAnswer = true;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _prompts.NoCdTextAsked.Should().Be(1);
        _burner.Calls.Should().Be(1);
        _burner.LastCdText.Should().BeNull();
    }

    [Fact]
    public async Task Burn_NotCdTextCapable_Declined_WritesNothing()
    {
        _media.Current = FakeMediaInfo.BlankCdR80 with { CdTextCapable = false };
        _prompts.NoCdTextAnswer = false;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Cancelled);
        outcome.Code.Should().Be("CdTextDeclined");
        _burner.Calls.Should().Be(0);
        _images.Built.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_CdTextCapable_SendsBlock()
    {
        await RunAsync(Project());

        _burner.LastCdText.Should().NotBeNull();
        _prompts.NoCdTextAsked.Should().Be(0);
    }

    [Fact]
    public async Task Burn_UsedCdrw_AsksEraseThenBurns()
    {
        var blankRw = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw };
        _media.Current = blankRw with { State = MediaState.Closed, CdTextCapable = false };
        _eraser.OnErase = () => _media.Current = blankRw;
        _prompts.EraseAnswer = true;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _prompts.EraseAsked.Should().Be(1);
        _eraser.Count.Should().Be(1);
        _burner.Calls.Should().Be(1);
        _burner.LastCdText.Should().NotBeNull("CD-Text capability is read again after the erase");
        _ui.Kinds.Should().ContainInOrder(LcdUpdateKind.Preparing, LcdUpdateKind.Erasing, LcdUpdateKind.Rec);
    }

    [Fact]
    public async Task Burn_UsedCdrw_OverCapacity_BlockedBeforeErasing()
    {
        // A 5-minute CD-RW cannot hold 12 minutes: nothing is asked or erased.
        _media.Current = FakeMediaInfo.BlankCdR80 with
        {
            Kind = MediaKind.CdRw, State = MediaState.Closed, LastLeadOutLba = 5 * 60 * 75,
        };
        _prompts.EraseAnswer = true;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be("OverCapacity");
        _prompts.EraseAsked.Should().Be(0);
        _eraser.Count.Should().Be(0);
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_UsedCdrw_CapacityUnknown_BlockedBeforeErasing()
    {
        _media.Current = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw, State = MediaState.Closed, LastLeadOutLba = 0 };
        _prompts.EraseAnswer = true;

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("CapacityUnknown");
        _eraser.Count.Should().Be(0);
    }

    [Fact]
    public async Task Burn_UsedCdrw_SimulationNotSupportedByMedium_BlockedBeforeErasing()
    {
        _settings.TestWrite = true;
        _prompts.FirstSimulationAnswer = true;
        _media.Current = FakeMediaInfo.BlankCdR80 with
        {
            Kind = MediaKind.CdRw, State = MediaState.Closed, TestWriteCapable = false,
        };
        _prompts.EraseAnswer = true;

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("TestWriteUnsupported");
        _eraser.Count.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Copies_UsedCdrwTooSmall_KeepsWaiting()
    {
        _settings.Copies = 2;
        var polls = 0;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _prompts.EraseAnswer = true;
        _delay = (_, _) =>
        {
            // First a used 5-minute CD-RW (too small: never erased), then a blank CD-R.
            _media.Current = ++polls == 1
                ? FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw, State = MediaState.Closed, LastLeadOutLba = 5 * 60 * 75 }
                : FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _eraser.Count.Should().Be(0);
        _prompts.EraseAsked.Should().Be(0);
        _burner.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Burn_ClosedAudioDisc_Blocked()
    {
        _media.Current = new MediaInfo(MediaKind.CdRom, MediaState.Closed, 0, 0, [], false, true, true, 141_975);

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Blocked);
        outcome.Code.Should().Be("DiscNotUsable");
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Simulation_ReloadedAsClosedAudioCdRom_NotHonored()
    {
        // The GU90N reports a finalized CD-R with the CD-ROM profile 0008h: that is a written disc, not "unreadable".
        _settings.TestWrite = true;
        var closedRom = new MediaInfo(MediaKind.CdRom, MediaState.Closed, 0, 0, [], false, true, true, 141_975);
        _burner.OnBurn = () => _media.Current = closedRom;
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = closedRom;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("TestWriteNotHonored");
        outcome.BurnedDespiteSimulation.Should().BeTrue();
    }

    [Fact]
    public void BurnMessages_WriteParametersNotHonored_BothLanguages()
    {
        BurnMessages.ForCode("WriteParametersNotHonored", "page 05h").Should()
                    .Contain("write settings").And.Contain("still blank").And.Contain("page 05h");
        Localizer.Instance.Language = "es";
        BurnMessages.ForCode("WriteParametersNotHonored", "page 05h").Should()
                    .Contain("parámetros de escritura").And.Contain("en blanco").And.Contain("page 05h");
    }

    [Fact]
    public async Task Burn_UsedCdrw_EraseDeclined_WritesNothing()
    {
        _media.Current = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw, State = MediaState.Closed };
        _prompts.EraseAnswer = false;

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("EraseDeclined");
        _eraser.Count.Should().Be(0);
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_EjectWhenDone_EjectsOnceAfterVerify()
    {
        _settings.EjectWhenDone = true;
        _settings.Verify = true;
        var ejectedAfterVerify = false;
        _handling.OnEject = () => ejectedAfterVerify = _verifier.Calls == 1;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _verifier.Calls.Should().Be(1);
        _handling.EjectCount.Should().Be(1);
        ejectedAfterVerify.Should().BeTrue("the disc is ejected only after the verification");
    }

    [Fact]
    public async Task Burn_EjectWhenDoneOff_DoesNotEject()
    {
        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _handling.EjectCount.Should().Be(0);
    }

    [Fact]
    public async Task Burn_EjectWhenDone_Failure_DoesNotEject()
    {
        _settings.EjectWhenDone = true;
        _burner.Throw = new BurnException("TransportError", "device removed");

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        _handling.EjectCount.Should().Be(0);
    }

    [Fact]
    public async Task Burn_EjectWhenDone_EjectFails_StillSuccess()
    {
        _settings.EjectWhenDone = true;
        _handling.OnEject = () => throw new OpticalException("eject refused");

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success, "the eject is best effort");
        _handling.EjectCount.Should().Be(1);
    }

    [Fact]
    public async Task Burn_EjectWhenDone_Copies2_EjectsBetweenAndOnceAtTheEnd()
    {
        _settings.EjectWhenDone = true;
        _settings.Copies = 2;
        var polls = 0;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            if (++polls % 2 == 0) _media.Current = FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(2);
        _handling.EjectCount.Should().Be(2, "one eject between the copies, one after the last copy");
    }

    [Fact]
    public async Task Burn_Copies3_EjectsAndWaitsForBlankBetween()
    {
        _settings.Copies = 3;
        var polls = 0;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            // First poll after the eject: tray still empty; second: a new blank disc.
            if (++polls % 2 == 0) _media.Current = FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(3);
        _burner.Calls.Should().Be(3);
        _handling.EjectCount.Should().Be(2);
        _images.Built.Should().ContainSingle("the image is reused by every copy").Which.Disposed.Should().BeTrue();
        _ui.Updates.Where(u => u.Kind == LcdUpdateKind.InsertDisc).Select(u => (u.N, u.Total))
           .Should().Equal((2, 3), (3, 3));
        _ui.Updates.Where(u => u.Kind == LcdUpdateKind.Copy).Select(u => (u.N, u.Total))
           .Should().Equal((1, 3), (2, 3), (3, 3));
        polls.Should().Be(4);
    }

    [Fact]
    public async Task Burn_Copies_BurntDiscReinserted_KeepsWaiting()
    {
        _settings.Copies = 2;
        var polls = 0;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _delay = (_, _) =>
        {
            // The tray never opened: the burnt disc is still there for two polls.
            if (++polls == 3) _media.Current = FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.CopiesDone.Should().Be(2);
        polls.Should().Be(3);
    }

    [Fact]
    public async Task Burn_VerifyOn_RefreshNeedsReload_ShowsCloseTrayThenVerifies()
    {
        _settings.Verify = true;
        _handling.RefreshResults.Enqueue(RefreshResult.NeedsReload);
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _handling.EjectCount.Should().Be(1);
        _verifier.Calls.Should().Be(1);
        outcome.Reports.Should().ContainSingle();
        _ui.Kinds.Should().ContainInOrder(LcdUpdateKind.Rec, LcdUpdateKind.Verify, LcdUpdateKind.CloseTray,
                                          LcdUpdateKind.Verify, LcdUpdateKind.VerifyResult);
        _ui.Updates.Last().Errors.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Verify_StillNoTocAfterReload_WarnsAndSkips()
    {
        _settings.Verify = true;
        _handling.RefreshResults.Enqueue(RefreshResult.NeedsReload);
        _handling.RefreshResults.Enqueue(RefreshResult.NeedsReload);

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.Warnings.Should().Contain("VerifyNoToc");
        _verifier.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Verify_CdTextNotVerifiable_ShownDistinctly()
    {
        _settings.Verify = true;
        _verifier.CdText = CdTextVerify.NotVerifiable;
        var lcd = new LcdViewModel(_settings);
        var ui = new ListProgress(u => u.ApplyTo(lcd));

        await Create().RunAsync(Project(), _settings, ui, default, _prompts);

        ui.Updates.Last().Should().Match<LcdUpdate>(u => u.Kind == LcdUpdateKind.VerifyResult && u.CdTextNotVerifiable);
        lcd.State.Should().Be(LcdState.VerifyOk);
        lcd.StateText.Should().Be("VERIFY OK · CD-TEXT N/V");
    }

    [Fact]
    public async Task Burn_Verify_Errors_ShowVerifyErrN()
    {
        _settings.Verify = true;
        _verifier.FailingSectors = 7;
        var lcd = new LcdViewModel(_settings);

        var outcome = await Create().RunAsync(Project(), _settings, new ListProgress(u => u.ApplyTo(lcd)), default, _prompts);

        outcome.VerifyOk.Should().BeFalse();
        lcd.StateText.Should().Be("VERIFY ERR 7");
    }

    [Fact]
    public async Task OutcomeText_VerifyErrors_LeadsWithTheFailure()
    {
        _settings.Verify = true;
        _settings.Copies = 2;
        _verifier.FailingSectors = 5;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.VerifyOk.Should().BeFalse();
        var text = BurnMessages.OutcomeText(outcome, 2);
        text.Should().StartWith("Verification failed: 2 tracks with errors.");
        text.Should().Contain("Burn completed: 2 of 2 copies.").And.EndWith("Errors found: try a lower speed or another disc.");
        Localizer.Instance.Language = "es";
        BurnMessages.OutcomeText(outcome, 2).Should().StartWith("Verificación con errores: 2 pistas.");
        BurnMessages.OutcomeText(outcome with { Reports = [outcome.Reports[0]] }, 2)
                    .Should().StartWith("Verificación con errores: 1 pista.");
    }

    [Fact]
    public async Task Burn_QuickVerify_PassesModeAndMarksTheResultAsSampled()
    {
        _settings.Verify = true;
        _settings.VerifyMode = VerifyMode.Quick;
        var lcd = new LcdViewModel(_settings);

        var outcome = await Create().RunAsync(Project(), _settings, new ListProgress(u => u.ApplyTo(lcd)), default, _prompts);

        _verifier.LastMode.Should().Be(VerifyMode.Quick);
        outcome.Reports.Should().ContainSingle().Which.Sampled.Should().BeTrue();
        lcd.StateText.Should().Be("VERIFY OK (QUICK)");
        BurnMessages.OutcomeText(outcome, 1).Should().Be(
            "Burn completed: 1 of 1 copies." + Environment.NewLine + "Quick verification: 19 % of the audio checked.");
        Dialogs.VerifyReportText(outcome).Should().Contain("Quick verification: 19 % of the audio checked.");
        Localizer.Instance.Language = "es";
        BurnMessages.OutcomeText(outcome, 1).Should().EndWith("Verificación rápida: 19 % del audio comprobado.");
        lcd.ShowVerifyResult(0, sampled: true);
        lcd.StateText.Should().Be("VERIFY OK (MUESTREO)");
    }

    [Fact]
    public async Task Burn_FullVerify_ByDefault_NoSamplingNote()
    {
        _settings.Verify = true;

        var outcome = await RunAsync(Project());

        _settings.VerifyMode.Should().Be(VerifyMode.Full);
        _verifier.LastMode.Should().Be(VerifyMode.Full);
        BurnMessages.QuickCoverageText(outcome).Should().BeNull();
        Dialogs.VerifyReportText(outcome).Should().NotContain("Quick");
    }

    [Fact]
    public async Task OutcomeText_CleanBurn_StartsWithSummary()
    {
        _settings.Verify = true;

        var outcome = await RunAsync(Project());

        BurnMessages.OutcomeText(outcome, 1).Should().Be("Burn completed: 1 of 1 copies.");
    }

    // ------------------------------------------------- verification error between copies

    [Fact]
    public async Task Burn_VerifyErrorOnCopy2Of3_AsksAtOnce_ContinueBurnsTheRest()
    {
        _settings.Verify = true;
        _settings.Copies = 3;
        _verifier.FailingSectors = 4;
        _verifier.FailOnCall = 2;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;
        var lcd = new LcdViewModel(_settings) { IsOperationActive = true };
        int? burnsWhenAsked = null;
        LcdState? stateWhenAsked = null;
        bool? spinningWhenAsked = null;
        _prompts.OnVerifyErrorAsked = () =>
        {
            burnsWhenAsked = _burner.Calls;
            stateWhenAsked = lcd.State;
            spinningWhenAsked = lcd.IsDiscSpinning;
        };

        var outcome = await Create().RunAsync(Project(), _settings, new ListProgress(u => u.ApplyTo(lcd)), default, _prompts);

        var asked = _prompts.VerifyErrorAsked.Should().ContainSingle().Subject;
        (asked.Copy, asked.Copies).Should().Be((2, 3));
        asked.Report!.Ok.Should().BeFalse();
        asked.Warning.Should().BeNull();
        burnsWhenAsked.Should().Be(2, "the failure is reported before the next copy is burned");
        stateWhenAsked.Should().Be(LcdState.VerifyErr, "VERIFY ERR stays on the LCD while the question is open");
        spinningWhenAsked.Should().BeFalse("the disc does not turn while waiting for the user");
        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(3);
        outcome.Reports.Should().HaveCount(3);
    }

    [Fact]
    public async Task Burn_VerifyErrorOnCopy2Of3_Stop_KeepsCopiesReportsAndEjectsWhenDone()
    {
        _settings.Verify = true;
        _settings.Copies = 3;
        _settings.EjectWhenDone = true;
        _verifier.FailingSectors = 4;
        _verifier.FailOnCall = 2;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;
        _prompts.ContinueAnswer = false;

        var outcome = await RunAsync(Project());

        _prompts.VerifyErrorAsked.Should().ContainSingle();
        outcome.Result.Should().Be(BurnResult.Cancelled);
        outcome.Code.Should().Be("StoppedAfterVerifyError");
        outcome.CopiesDone.Should().Be(2);
        outcome.Reports.Should().HaveCount(2);
        outcome.Reports[1].Ok.Should().BeFalse();
        outcome.VerifyOk.Should().BeFalse();
        outcome.Copies.Select(c => (c.Number, c.Total, c.Written, c.Report?.Ok)).Should()
               .Equal((1, 3, true, (bool?)true), (2, 3, true, (bool?)false));
        _burner.Calls.Should().Be(2);
        _handling.EjectCount.Should().Be(2, "one eject between the copies, one because of Eject when done");
        _images.Built.Should().ContainSingle().Which.Disposed.Should().BeTrue();
        var text = BurnMessages.OutcomeText(outcome, 3);
        text.Should().StartWith("Stopped after copy 2: its verification found errors.");
        text.Should().EndWith("Errors found: try a lower speed or another disc.");
        Dialogs.VerifyReportText(outcome).Should().Contain("Copy 1").And.Contain("Copy 2");
        Localizer.Instance.Language = "es";
        BurnMessages.OutcomeText(outcome, 3).Should().StartWith("Se detuvo tras la copia 2: su verificación encontró errores.");
    }

    [Fact]
    public async Task Burn_VerifyErrorOnLastCopy_NoQuestion()
    {
        _settings.Verify = true;
        _settings.Copies = 3;
        _verifier.FailingSectors = 4;
        _verifier.FailOnCall = 3;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;

        var outcome = await RunAsync(Project());

        _prompts.VerifyErrorAsked.Should().BeEmpty("nothing is left to decide after the last copy");
        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(3);
        outcome.VerifyOk.Should().BeFalse();
    }

    [Fact]
    public async Task Burn_VerifyError_WithoutPrompts_GoesOn()
    {
        _settings.Verify = true;
        _settings.Copies = 3;
        _verifier.FailingSectors = 4;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;

        var outcome = await Create().RunAsync(Project(), _settings, _ui, default, prompts: null);

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(3);
        outcome.Reports.Should().HaveCount(3);
    }

    [Fact]
    public async Task Burn_VerifyCouldNotFinish_AsksWithTheWarning()
    {
        _settings.Verify = true;
        _settings.Copies = 2;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;
        _verifier.ThrowOnCall = 1;
        _verifier.Error = new OpticalException("read failed");
        var lcd = new LcdViewModel(_settings) { IsOperationActive = true };
        LcdState? stateWhenAsked = null;
        _prompts.OnVerifyErrorAsked = () => stateWhenAsked = lcd.State;

        var outcome = await Create().RunAsync(Project(), _settings, new ListProgress(u => u.ApplyTo(lcd)), default, _prompts);

        var asked = _prompts.VerifyErrorAsked.Should().ContainSingle().Subject;
        asked.Report.Should().BeNull();
        asked.Warning.Should().Be("VerifyFailed:read failed");
        (asked.Copy, asked.Copies).Should().Be((1, 2));
        stateWhenAsked.Should().Be(LcdState.VerifyErr);
        BurnMessages.WarningText(asked.Warning!).Should().Be("The verification could not finish: read failed");
        outcome.Result.Should().Be(BurnResult.Success);
        outcome.CopiesDone.Should().Be(2);
    }

    [Fact]
    public async Task Burn_CdTextMismatchOnCopy1_AsksBeforeCopy2()
    {
        _settings.Verify = true;
        _settings.Copies = 2;
        _verifier.CdText = CdTextVerify.Mismatch;
        _verifier.FailOnCall = 1;
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;

        var outcome = await RunAsync(Project());

        _prompts.VerifyErrorAsked.Should().ContainSingle().Which.Report!.CdText.Should().Be(CdTextVerify.Mismatch);
        outcome.Reports.Select(r => r.Ok).Should().Equal(false, true);
    }

    [Fact]
    public void VerifyReportText_CdTextMismatch_ShowsReadBackDetailAndHint()
    {
        var tracks = new[] { new TrackVerify(1, true, 0, 0, 0x12345678) };
        var badCrc = new VerifyReport(true, CdTextVerify.Mismatch, tracks, 6)
        {
            CdTextDetail = new CdTextCheck(3, 120, 118, 2, []),
        };
        var fields = badCrc with { CdTextDetail = new CdTextCheck(3, 120, 120, 0, ["Title/0", "Performer/3"]) };

        var text = Dialogs.VerifyReportText(badCrc);
        text.Should().Contain("CD-Text: 3 reads, 2 of 120 packs with a bad CRC" + Environment.NewLine);
        text.Should().Contain("a disc or drive read problem");
        Dialogs.VerifyReportText(fields).Should().Contain("CD-Text: 3 reads, 0 of 120 packs with a bad CRC; fields: Title/0, Performer/3")
                                        .And.Contain("does not match the project's data");
        Dialogs.VerifyReportText(badCrc with { CdText = CdTextVerify.Ok }).Should().NotContain("packs");
        Dialogs.VerifyReportText(badCrc with { CdTextDetail = null }).Should().NotContain("packs");

        Localizer.Instance.Language = "es";
        Dialogs.VerifyReportText(fields).Should().Contain("CD-Text: 3 lecturas, 0 de 120 paquetes con CRC inválido; campos: Title/0, Performer/3")
                                        .And.Contain("no coincide con los datos del proyecto");
        Dialogs.VerifyReportText(badCrc).Should().Contain("problema de lectura del disco o la unidad");
    }

    [Fact]
    public async Task Burn_TestWriteNotHonored_ShowsMessageAndHidesOptionForDrive()
    {
        _watcher.Transport = () => new InquiryTransport("HL-DT-ST", "DVD+-RW GU90N", "A1C2");
        _settings.TestWrite = true;
        _settings.Verify = false;
        BurnsForRealDespiteSimulation();

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("TestWriteNotHonored");
        outcome.BurnedDespiteSimulation.Should().BeTrue();
        outcome.Simulated.Should().BeFalse("the disc was burned for real");
        outcome.CopiesDone.Should().Be(1);
        BurnMessages.Describe(outcome).Should().Be(
            "The drive IGNORED the simulation and BURNED THE DISC FOR REAL. The CD is now written and cannot be reused.");
        Localizer.Instance.Language = "es";
        BurnMessages.Describe(outcome).Should().Be(
            "La unidad IGNORÓ la simulación y GRABÓ EL DISCO DE VERDAD. El CD quedó grabado y no se puede reutilizar.");

        // It is a real burn: verified automatically, even with verification off.
        _verifier.Calls.Should().Be(1);
        outcome.Reports.Should().ContainSingle();

        // Persisted per drive identity (vendor|product|firmware), not per session.
        _settings.TestWriteNotHonoredDrives.Should().Equal("HL-DT-ST|DVD+-RW GU90N|A1C2");
        _settings.TestWrite.Should().BeFalse();
        _saves.Should().BeGreaterThan(0);
        var afterRestart = new DriveFlags(_settings);
        afterRestart.Learn(new DriveId("other-imapi-id", "HL-DT-ST DVD+-RW GU90N (G:\\)"), new DriveIdentity("HL-DT-ST", "DVD+-RW GU90N", "A1C2"));
        afterRestart.TestWriteAvailable(new DriveId("other-imapi-id", "x")).Should().BeFalse();

        var store = new SettingsStore(Path.GetTempPath(), Path.GetTempPath());
        using var options = new OptionsViewModel(_settings, store, _watcher, _flags);
        options.TestWriteAvailable.Should().BeFalse("the simulation option is hidden for this drive");

        _settings.TestWrite = true;
        (await RunAsync(Project())).Code.Should().Be("TestWriteUnsupported");
    }

    [Fact]
    public async Task Burn_TestWriteNotHonored_VerifyCancelled_KeepsNotHonoredOutcome()
    {
        using var cts = new CancellationTokenSource();
        _settings.TestWrite = true;
        BurnsForRealDespiteSimulation();
        _verifier.OnVerify = () =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
        };

        var outcome = await RunAsync(Project(), ct: cts.Token);

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("TestWriteNotHonored");
        outcome.BurnedDespiteSimulation.Should().BeTrue();
        outcome.Warnings.Should().Contain("VerifyCancelled");
        BurnMessages.Warnings(outcome).Should().Contain("The verification was cancelled.");
        _settings.TestWriteNotHonoredDrives.Should().ContainSingle("the drive is flagged even though the run was cancelled");
        _images.Built.Single().Disposed.Should().BeTrue();
    }

    /// <summary>
    /// The drive ignores Test Write: the disc is closed after the "simulation" and still closed after the reload.
    /// </summary>
    private void BurnsForRealDespiteSimulation()
    {
        var closed = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _burner.OnBurn = () => _media.Current = closed;
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = closed;
            return Task.CompletedTask;
        };
    }

    /// <summary>GU90N: right after a simulation the drive reports a phantom CLOSED disc; after a reload it is blank.</summary>
    private void PhantomClosedAfterSimulation()
    {
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };
    }

    [Fact]
    public async Task Burn_Simulation_EjectWhenDone_KeepsTheReloadFlowOnly()
    {
        _watcher.Transport = () => new InquiryTransport("HL-DT-ST", "DVD+-RW GU90N", "A1C2");
        _settings.TestWrite = true;
        _settings.EjectWhenDone = true;
        PhantomClosedAfterSimulation();

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.Simulated.Should().BeTrue();
        _handling.EjectCount.Should().Be(1, "only the reload eject of the simulation check; no extra eject at the end");
    }

    [Fact]
    public async Task Burn_Simulation_PhantomClosedState_ReloadsThenConfirmsBlank()
    {
        _watcher.Transport = () => new InquiryTransport("HL-DT-ST", "DVD+-RW GU90N", "A1C2");
        _settings.TestWrite = true;
        PhantomClosedAfterSimulation();
        var lcd = new LcdViewModel(_settings);
        Localizer.Instance.Language = "es";
        var ui = new ListProgress(u => u.ApplyTo(lcd));
        string? shown = null;
        _handling.OnEject = () =>
        {
            _media.Current = null;
            shown = null;
        };
        var delay = _delay;
        _delay = (t, ct) =>
        {
            shown ??= lcd.AlertLine;
            return delay(t, ct);
        };

        var outcome = await Create().RunAsync(Project(), _settings, ui, default, _prompts);

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.Code.Should().BeNull("the phantom closed state right after the simulation is not a real burn");
        outcome.Simulated.Should().BeTrue();
        outcome.BurnedDespiteSimulation.Should().BeFalse();
        _handling.EjectCount.Should().Be(1, "the disc is ejected so that the drive forgets the simulation");
        ui.Kinds.Should().ContainInOrder(LcdUpdateKind.Rec, LcdUpdateKind.ReloadForSimulationCheck);
        shown.Should().Be("SACA Y VUELVE A METER EL DISCO PARA COMPROBAR LA SIMULACIÓN");
        _flags.TestWriteConfirmed(Drive).Should().BeTrue("the reloaded disc is blank");
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
        _verifier.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Simulation_EjectFails_WaitsForDiscRemovedAndReinserted()
    {
        _settings.TestWrite = true;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => throw new OpticalException("eject refused");
        var polls = 0;
        _delay = (_, _) =>
        {
            // Phantom state for two polls (the user has not taken the disc out yet), then out, then back in.
            _media.Current = ++polls switch
            {
                <= 2 => FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed },
                3 => null,
                _ => FakeMediaInfo.BlankCdR80,
            };
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Code.Should().BeNull();
        outcome.Simulated.Should().BeTrue();
        polls.Should().Be(4, "the disc state is read only after it was taken out and put back");
        _flags.TestWriteConfirmed(Drive).Should().BeTrue();
    }

    [Fact]
    public async Task Burn_Simulation_EjectAcknowledgedButDiscNeverAbsent_PromptsAgainBeforeJudging()
    {
        // The drive acknowledged START STOP but the disc never showed as absent: the phantom state must not be judged.
        _settings.TestWrite = true;
        var phantom = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _burner.OnBurn = () => _media.Current = phantom;
        _handling.OnEject = () =>
        {
            if (_handling.EjectCount == 2) _media.Current = null; // the second eject really unloads
        };
        var polls = 0;
        _delay = (_, _) =>
        {
            polls++;
            if (_media.Current is null) _media.Current = FakeMediaInfo.BlankCdR80;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Code.Should().BeNull("a disc that was never seen absent is not judged");
        outcome.Simulated.Should().BeTrue();
        _handling.EjectCount.Should().Be(2, "the user is asked again after the unload timeout");
        _ui.Kinds.Count(k => k == LcdUpdateKind.ReloadForSimulationCheck).Should().Be(2);
        polls.Should().BeGreaterThanOrEqualTo((int)(TimeSpan.FromSeconds(30) / TimeSpan.FromSeconds(2)));
        _flags.TestWriteConfirmed(Drive).Should().BeTrue();
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_Simulation_DifferentBlankDiscReinserted_NoVerdict()
    {
        _settings.TestWrite = true;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80 with { LastLeadOutLba = 336_075 }; // a 74-min blank
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("SimulationOtherDisc");
        outcome.Simulated.Should().BeFalse();
        BurnMessages.Describe(outcome).Should().Contain("different disc");
        Localizer.Instance.Language = "es";
        BurnMessages.Describe(outcome).Should().Contain("otro disco");
        _flags.TestWriteConfirmed(Drive).Should().BeFalse();
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_Simulation_DifferentWrittenDiscReinserted_NotFlaggedAsNotHonored()
    {
        _settings.TestWrite = true;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed, LeadInStartLba = -11_077 };
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("SimulationOtherDisc");
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
        _verifier.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Burn_Simulation_WrittenDiscWithUnreadableAtip_StillNotHonored()
    {
        // A closed disc may report no lead-in / lead-out (FFh fields, no ATIP): unknown values do not count as "another disc".
        _settings.TestWrite = true;
        var closed = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed, LeadInStartLba = 0, LastLeadOutLba = 0 };
        _burner.OnBurn = () => _media.Current = closed;
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = closed;
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Code.Should().Be("TestWriteNotHonored");
    }

    [Fact]
    public async Task Burn_Simulation_CancelledWhileWaitingForReload_DriveNotJudged()
    {
        using var cts = new CancellationTokenSource();
        _settings.TestWrite = true;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project(), ct: cts.Token);

        outcome.Result.Should().Be(BurnResult.Cancelled);
        _flags.TestWriteConfirmed(Drive).Should().BeFalse();
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
    }

    [Fact]
    public async Task Burn_Verify_DiscEjectedAfterBurn_AsksToReinsertThenVerifiesOnce()
    {
        // GU90N: Windows ejected the disc right after the burn; the verifier aborts with NoMedium at once.
        _settings.Verify = true;
        _verifier.ThrowOnCall = 1;
        _verifier.Error = new MediumLostException(MediumLostException.NoMedium, "No disc in the drive");
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.Warnings.Should().BeEmpty();
        _verifier.Calls.Should().Be(2);
        outcome.Reports.Should().ContainSingle();
        _ui.Kinds.Should().ContainInOrder(LcdUpdateKind.Verify, LcdUpdateKind.CloseTray, LcdUpdateKind.Verify,
                                          LcdUpdateKind.VerifyResult);
    }

    [Fact]
    public async Task Burn_Verify_MediumLostTwice_WarnsWithoutLooping()
    {
        _settings.Verify = true;
        _verifier.ThrowAlways = true;
        _verifier.Error = new MediumLostException(MediumLostException.MediumChanged, "The disc was changed");

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        _verifier.Calls.Should().Be(2, "one retry after the reinsert, no more");
        outcome.Warnings.Should().ContainSingle().Which.Should().StartWith("VerifyFailed:");
        outcome.Reports.Should().BeEmpty();
    }

    [Fact]
    public void BurnMessages_SimulationUnchecked_BothLanguages()
    {
        Localizer.Instance.Language = "es";
        BurnMessages.ForCode("SimulationUnchecked").Should().Contain("simulación");
        BurnMessages.ForCode("SimulationOtherDisc").Should().Contain("otro disco");
        Localizer.Instance.Language = "en";
        BurnMessages.ForCode("SimulationUnchecked").Should().Contain("simulation");
        BurnMessages.ForCode("SimulationOtherDisc").Should().Contain("simulation");
    }

    [Fact]
    public async Task Burn_Simulation_ReloadedDiscUnreadable_WarnsAndDoesNotJudgeDrive()
    {
        _settings.TestWrite = true;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = null;
        _delay = (_, _) =>
        {
            _media.Current = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.Other, State = MediaState.Closed };
            return Task.CompletedTask;
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("SimulationUnchecked");
        outcome.Simulated.Should().BeFalse("nothing proves the disc stayed blank");
        outcome.BurnedDespiteSimulation.Should().BeFalse();
        BurnMessages.Describe(outcome).Should().Contain("unchecked");
        _flags.TestWriteConfirmed(Drive).Should().BeFalse();
        _settings.TestWriteNotHonoredDrives.Should().BeEmpty();
    }

    [Fact]
    public async Task Prompt_OnUiContext_HonoursCancellation()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            using var cts = new CancellationTokenSource();
            var prompts = new HangingPrompts();
            _settings.TestWrite = true;

            var run = Create().RunAsync(Project(), _settings, _ui, cts.Token, prompts);
            (await Task.WhenAny(prompts.Asked.Task, Task.Delay(10_000))).Should().Be(prompts.Asked.Task);
            cts.Cancel();

            (await Task.WhenAny(run, Task.Delay(10_000))).Should().Be(run, "cancel completes a pending prompt");
            (await run).Result.Should().Be(BurnResult.Cancelled);
            _burner.Calls.Should().Be(0);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
    [Fact]
    public async Task Burn_FirstSimulation_WarnsDefaultNoThenConfirmsDrive()
    {
        _settings.TestWrite = true;
        _prompts.FirstSimulationAnswer = false;

        var declined = await RunAsync(Project());

        declined.Code.Should().Be("SimulationDeclined");
        _burner.Calls.Should().Be(0);

        _prompts.FirstSimulationAnswer = true;
        (await RunAsync(Project())).Simulated.Should().BeTrue();
        _flags.TestWriteConfirmed(Drive).Should().BeTrue("the disc stayed blank");

        await RunAsync(Project());
        _prompts.FirstSimulationAsked.Should().Be(2, "a confirmed drive is not warned again");
    }

    [Fact]
    public async Task Burn_SimulationOnUsedCdrw_ErasePromptSaysEraseIsReal()
    {
        var blankRw = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw };
        _media.Current = blankRw with { State = MediaState.Closed };
        _eraser.OnErase = () => _media.Current = blankRw;
        _settings.TestWrite = true;
        _prompts.EraseAnswer = true;

        await RunAsync(Project());

        _prompts.EraseAskedInSimulation.Should().BeTrue();
        _eraser.Count.Should().Be(1);
        Localizer.Instance["EraseConfirmTextSimulation"].Should().Contain("REAL");
    }

    [Fact]
    public async Task Burn_TestWrite_SinglePassNoVerify()
    {
        _settings.TestWrite = true;
        _settings.Copies = 3;
        _settings.Verify = true;

        var outcome = await RunAsync(Project());

        outcome.Simulated.Should().BeTrue();
        _burner.Calls.Should().Be(1);
        _burner.LastOptions!.TestWrite.Should().BeTrue();
        _verifier.Calls.Should().Be(0);
        _prompts.VerifyErrorAsked.Should().BeEmpty("a simulation is a single pass without verification");
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(MusicBurner.Audio.Native.AudioBackendException))]
    [InlineData(typeof(OpticalException))]
    public async Task Burn_VerifyThrows_WarningKeepsCopiesAndReports(Type error)
    {
        _settings.Verify = true;
        _settings.Copies = 2;
        _burner.OnBurn = () => _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        _handling.OnEject = () => _media.Current = FakeMediaInfo.BlankCdR80;
        _verifier.ThrowOnCall = 2;
        _verifier.Error = error == typeof(OpticalException) ? new OpticalException("read failed") : (Exception)Activator.CreateInstance(error, "read failed")!;

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success, "a good burn is not a failure because verification broke");
        outcome.CopiesDone.Should().Be(2);
        outcome.Reports.Should().ContainSingle("the first copy's report is kept");
        outcome.Warnings.Should().Contain("VerifyFailed:read failed");
    }
    [Fact]
    public void Estimate_IncludesVerify()
    {
        const long sectors = 60 * 60 * 75;
        var burn = TimeSpan.FromSeconds(sectors / (16.0 * 75)) + TimeSpan.FromSeconds(30);
        var read = TimeSpan.FromSeconds(sectors / (24.0 * 75));

        BurnEstimate.Compute(sectors, 16, verify: false, readSpeedX: 24).Should().Be(burn);
        BurnEstimate.Compute(sectors, 16, verify: true, readSpeedX: 24).Should().Be(burn + read);
        BurnEstimate.Compute(sectors, 16, verify: true, readSpeedX: 48).Should().Be(burn + read / 2);
        BurnEstimate.Compute(sectors, 16, verify: true, readSpeedX: 24, verifyFraction: BurnEstimate.QuickVerifyFraction)
            .Should().BeCloseTo(burn + read * BurnEstimate.QuickVerifyFraction, TimeSpan.FromMilliseconds(1));
    }

    // ---------------------------------------------------------------- progress, warnings, drive monitor

    [Theory]
    [InlineData(BurnPhase.Preparing, 0.5, 0.0)]
    [InlineData(BurnPhase.LeadIn, 1.0, 0.05)]
    [InlineData(BurnPhase.Program, 0.5, 0.5)]
    [InlineData(BurnPhase.Program, 1.0, 0.95)]
    [InlineData(BurnPhase.Finalizing, 1.0, 1.0)]
    public void RecFraction_WeightsLeadIn5Program90Finalizing5(BurnPhase phase, double f, double expected) =>
        BurnCoordinator.RecFraction(new BurnProgress(phase, f)).Should().BeApproximately(expected, 1e-9);

    [Fact]
    public async Task Burn_ReportsRecPercentWithSpeed()
    {
        _burner.Progress = [new(BurnPhase.LeadIn, 1), new(BurnPhase.Program, 0.5), new(BurnPhase.Finalizing, 1)];

        await Create().RunAsync(Project(), _settings, _ui, default, _prompts, speedX: 24);

        var recs = _ui.Updates.Where(u => u.Kind == LcdUpdateKind.Rec).ToList();
        recs.Should().OnlyContain(u => u.SpeedX == 24);
        recs.Select(u => Math.Round(u.Fraction, 2)).Should().Contain([0.05, 0.5, 1.0]);
        _burner.LastOptions!.SpeedX.Should().Be(24);
    }

    [Fact]
    public async Task Burn_PreventAllowFailsAfterClose_IsWarningNotFailure()
    {
        _watcher.Transport = () => new ScriptedTransport(failOpcode: 0x1E);
        _burner.OnBurnTransport = t =>
        {
            // What SaoBurner does at the end: writes, SYNCHRONIZE CACHE, then PREVENT ALLOW (fails).
            Exec(t, 0x2A);
            Exec(t, 0x35);
            if (!Exec(t, 0x1E)) throw new BurnException("DriveError", "unlock failed");
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Success);
        outcome.Warnings.Should().Contain("UnlockFailed");
        BurnMessages.Warnings(outcome).Should().ContainSingle().Which.Should().Contain("tray");
    }

    [Fact]
    public async Task Burn_WriteFailsThenAbortFlush_StaysFailure()
    {
        _watcher.Transport = () => new ScriptedTransport(failOpcode: 0x2A);
        _burner.OnBurnTransport = t =>
        {
            Exec(t, 0x2A);
            Exec(t, 0x35); // abort flush
            Exec(t, 0x1E);
            throw new BurnException("DriveError", "write error");
        };

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("DriveError");
    }

    [Fact]
    public async Task Burn_SuspendsDriveMonitorWhileHoldingDrive()
    {
        using var monitor = new DriveMonitor(new DriveMediaSource(_watcher, _media), _settings);
        var suspendedDuringBurn = false;
        _burner.OnBurn = () => suspendedDuringBurn = monitor.IsSuspended;

        await RunAsync(Project(), Create(monitor));

        suspendedDuringBurn.Should().BeTrue();
        monitor.IsSuspended.Should().BeFalse("polling resumes after the burn");
    }

    [Fact]
    public async Task DriveMonitor_Suspended_DoesNotQueryTheDrive()
    {
        using var monitor = new DriveMonitor(new DriveMediaSource(_watcher, _media), _settings);
        await monitor.QueryAsync();
        var before = _media.Queries;

        using (await monitor.SuspendAsync())
        {
            var snap = await monitor.QueryAsync();
            snap.Media.Should().NotBeNull("the last snapshot is returned");
            _media.Queries.Should().Be(before);
        }

        await monitor.QueryAsync();
        _media.Queries.Should().Be(before + 1);
    }

    [Fact]
    public async Task DriveMonitor_Poll_FullQueryOnlyOnFirstPollOrMediaChange()
    {
        var drive = new GesnTransport();
        _watcher.Transport = () => drive;
        using var monitor = new DriveMonitor(new DriveMediaSource(_watcher, _media), _settings);
        var events = new List<MediaSnapshot>();
        monitor.MediaChanged += (_, s) => events.Add(s);

        var first = await monitor.PollOnceAsync();
        _media.Queries.Should().Be(1, "the first poll reads the medium in full");

        (await monitor.PollOnceAsync()).Should().BeSameAs(first);
        await monitor.PollOnceAsync();
        _media.Queries.Should().Be(1, "no media event: TEST UNIT READY + GET EVENT STATUS only");
        drive.Commands.Should().Contain(new byte[] { 0x00, 0x4A }).And.NotContain((byte)0x46);

        // New media event: read in full, and announce the new disc.
        drive.EventCode = 2;
        _media.Current = FakeMediaInfo.BlankCdR80 with { Kind = MediaKind.CdRw };
        await monitor.PollOnceAsync();
        _media.Queries.Should().Be(2);
        monitor.Last!.Media!.Kind.Should().Be(MediaKind.CdRw);

        // Tray emptied without an event (TEST UNIT READY says no medium): read again.
        drive.EventCode = 0;
        drive.NoMedium = true;
        _media.Current = null;
        await monitor.PollOnceAsync();
        _media.Queries.Should().Be(3);
        monitor.Last!.Media!.Kind.Should().Be(MediaKind.None);
        events.Should().HaveCount(3);
    }

    [Fact]
    public async Task DriveMonitor_Poll_UnitAttention_ReadsAgain()
    {
        var drive = new GesnTransport();
        _watcher.Transport = () => drive;
        using var monitor = new DriveMonitor(new DriveMediaSource(_watcher, _media), _settings);
        await monitor.PollOnceAsync();

        drive.UnitAttention = true;
        await monitor.PollOnceAsync();

        _media.Queries.Should().Be(2);
    }

    /// <summary>Answers TEST UNIT READY and GET EVENT STATUS NOTIFICATION (media class); records opcodes.</summary>
    private sealed class GesnTransport : IMmcTransport
    {
        public List<byte> Commands { get; } = [];

        public byte EventCode { get; set; }

        public bool NoMedium { get; set; }

        public bool UnitAttention { get; set; }

        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName) { }

        public void ReleaseExclusive() { }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            Commands.Add(cdb[0]);
            switch (cdb[0])
            {
                case 0x00 when UnitAttention:
                    UnitAttention = false;
                    return new MmcResult(false, new MmcSense(6, 0x28, 0), 0);
                case 0x00 when NoMedium:
                    return new MmcResult(false, new MmcSense(2, 0x3A, 0), 0);
                case 0x4A:
                    byte[] e = [0, 6, 0x04, 0x10, EventCode, (byte)(NoMedium ? 0 : 0x02), 0, 0];
                    e.CopyTo(dataIn);
                    return new MmcResult(true, default, e.Length);
                default:
                    return new MmcResult(true, default, 0);
            }
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task DriveMonitor_RaisesMediaChangedOnlyOnChange()
    {
        using var monitor = new DriveMonitor(new DriveMediaSource(_watcher, _media), _settings);
        var events = new List<MediaSnapshot>();
        monitor.MediaChanged += (_, s) => events.Add(s);

        await monitor.QueryAsync();
        await monitor.QueryAsync();
        _media.Current = FakeMediaInfo.BlankCdR80 with { WriteSpeedsX = [24, 16, 10] };
        await monitor.QueryAsync();
        _media.Current = null;
        await monitor.QueryAsync();

        events.Should().HaveCount(2);
        events[^1].Media!.Kind.Should().Be(MediaKind.None);
    }

    [Fact]
    public async Task Burn_NoDisc_Blocked()
    {
        _media.Current = null;
        (await RunAsync(Project())).Code.Should().Be("NoDisc");
    }

    [Fact]
    public async Task Burn_MissingFile_BlockedAndMarked()
    {
        var p = Project();
        var c = new BurnCoordinator(new DriveMediaSource(_watcher, _media), _burner, _eraser, _verifier, _images, _handling, _flags)
        {
            FileExists = path => !path.EndsWith("02.flac", StringComparison.Ordinal),
        };

        var outcome = await RunAsync(p, c);

        outcome.Code.Should().Be("MissingFiles");
        outcome.Detail.Should().Be("02.flac");
        p.Tracks[1].IsMissing.Should().BeTrue();
        _burner.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData(BurnResult.Success)]
    [InlineData(BurnResult.Failed)]
    [InlineData(BurnResult.Cancelled)]
    public async Task RecAsync_EndsLcdOperation_OnSuccessFailureAndCancel(BurnResult result)
    {
        // No UI context: LCD updates are applied in order on the reporting thread (the Avalonia dispatcher is FIFO).
        SynchronizationContext.SetSynchronizationContext(null);
        using var cts = new CancellationTokenSource();
        if (result == BurnResult.Failed) _burner.Throw = new BurnException("DriveError", "x");
        var store = new SettingsStore(Path.GetTempPath(), Path.GetTempPath());
        var tracks = new TrackListViewModel(Project(), _settings);
        var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, _watcher, new LcdViewModel(_settings),
            new ActionBarViewModel(_settings), ProjectSummary.Empty, _media, tracks, burner: Create()));
        await vm.RefreshMediaAsync();
        if (result == BurnResult.Cancelled)
        {
            _burner.OnBurn = () =>
            {
                vm.CancelBurn();
                throw new OperationCanceledException();
            };
        }
        var wasLocked = false;
        _burner.OnBurnTransport = _ => wasLocked = tracks.IsLocked && vm.IsBurning;
        LcdState? shownDuringDialog = null;

        var outcome = await vm.RecAsync(_prompts, _ =>
        {
            shownDuringDialog = vm.Lcd.State;
            return Task.CompletedTask;
        });

        outcome!.Result.Should().Be(result);
        wasLocked.Should().BeTrue("editing is locked during the burn");
        shownDuringDialog.Should().Be(LcdState.Rec, "the LCD keeps the operation until the result was seen");
        vm.Lcd.InOperation.Should().BeFalse();
        vm.Lcd.State.Should().Be(LcdState.Ready);
        vm.IsBurning.Should().BeFalse();
        tracks.IsLocked.Should().BeFalse();
    }

    [Fact]
    public async Task RecAsync_WritesBurnReport_ButNotForARunBlockedBeforeWriting()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var folder = Path.Combine(Path.GetTempPath(), "mb-rep-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 12, 5, 14, 3, 22);
            var reports = new BurnReportStore(folder, () => now);
            _settings.Verify = true;
            _verifier.FailingSectors = 4;
            var store = new SettingsStore(Path.GetTempPath(), Path.GetTempPath());
            var tracks = new TrackListViewModel(Project(), _settings);
            var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, _watcher, new LcdViewModel(_settings),
                new ActionBarViewModel(_settings), ProjectSummary.Empty, _media, tracks, burner: Create(), reports: reports));
            await vm.RefreshMediaAsync();

            var outcome = await vm.RecAsync(_prompts);

            outcome!.VerifyOk.Should().BeFalse();
            vm.LastReportPath.Should().Be(Path.Combine(folder, "burn-20261205-140322-FAIL.txt"));
            var text = File.ReadAllText(vm.LastReportPath!);
            text.Should().StartWith(BurnReportStore.StatusFail).And.Contain("Noches de ruta — Los Faros")
                .And.Contain("Drive: F: GU90N").And.Contain("Copy 1/1: written");

            // Blocked before anything was written (no disc): no report.
            _media.Current = null;
            (await vm.RecAsync(_prompts))!.Code.Should().Be("NoDisc");
            vm.LastReportPath.Should().BeNull();
            Directory.GetFiles(folder).Should().ContainSingle();
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    // ---------------------------------------------------------------- messages

    [Theory]
    [InlineData("NoAtip")]
    [InlineData("OverCapacity")]
    [InlineData("TestWriteNotHonored")]
    [InlineData("ExclusiveAccessDenied")]
    [InlineData("TransportError")]
    [InlineData("DriveError")]
    [InlineData("NoDisc")]
    [InlineData("DiscNotBlank")]
    [InlineData("WriteParametersUnavailable")]
    [InlineData("AudioFormat")]
    [InlineData("AudioDrm")]
    [InlineData("AudioCorrupt")]
    [InlineData("AudioChanged")]
    [InlineData("InsufficientTempSpace")]
    [InlineData("CdTextOver")]
    [InlineData("TooManyTracks")]
    [InlineData("TrackTooShort")]
    [InlineData("MissingFiles")]
    [InlineData("UnlockFailed")]
    [InlineData("StoppedAfterVerifyError")]
    public void BurnMessages_EveryCodeLocalizedInBothLanguages(string code)
    {
        foreach (var lang in new[] { "en", "es" })
        {
            Localizer.Instance.Language = lang;
            var text = BurnMessages.ForCode(code, "x");
            text.Should().NotStartWith("Error " + code, $"{code} needs a {lang} text");
            text.Should().NotContain("Burn_");
        }
    }

    [Fact]
    public void BurnMessages_AudioChanged_Spanish()
    {
        Localizer.Instance.Language = "es";
        var ex = new MusicBurner.Audio.UnsupportedAudioException(@"C:\m\01.flac", MusicBurner.Audio.UnsupportedAudioReason.Changed, "changed");
        BurnMessages.ForAudio(ex).Should().Be("01.flac: archivo cambiado desde la importación. Quítalo y vuelve a agregarlo.");
    }

    [Fact]
    public async Task Burn_SourceChangedSinceImport_FailsWithAudioChanged()
    {
        _images.BuildError = new MusicBurner.Audio.UnsupportedAudioException(@"C:\music\02.flac",
            MusicBurner.Audio.UnsupportedAudioReason.Changed, "changed");

        var outcome = await RunAsync(Project());

        outcome.Result.Should().Be(BurnResult.Failed);
        outcome.Code.Should().Be("AudioChanged");
        BurnMessages.Describe(outcome).Should().Be("02.flac: file changed since import. Remove it and add it again.");
        _burner.Calls.Should().Be(0);
    }

    // ---------------------------------------------------------------- fakes

    private static bool Exec(IMmcTransport t, byte op) => t.Execute([op, 0, 0, 0, 0, 0, 0, 0, 0, 0], [], [], TimeSpan.FromSeconds(1)).Ok;

    private sealed class MutableMedia : IMediaInfoProvider
    {
        public MediaInfo? Current { get; set; } = FakeMediaInfo.BlankCdR80;

        public int Queries { get; private set; }

        /// <summary>Set by an eject: the next query reports no disc (the tray is open), then the disc is back.</summary>
        public bool Ejected { get; set; }

        public MediaInfo Query(IMmcTransport t)
        {
            Queries++;
            if (Ejected)
            {
                Ejected = false;
                return NoDisc;
            }

            return Current ?? NoDisc;
        }

        private static readonly MediaInfo NoDisc = new(MediaKind.None, MediaState.None, 0, 0, [], false, false, false);
    }

    private sealed class TestWatcher : IDriveWatcher
    {
        public Func<IMmcTransport> Transport { get; set; } = () => new FakeMmcTransport();

        public IReadOnlyList<DriveId> Drives { get; } = [Drive];

        public event EventHandler? DrivesChanged
        {
            add { }
            remove { }
        }

        public IMmcTransport Open(DriveId id) => Transport();
    }

    private sealed class ScriptedTransport(byte failOpcode) : IMmcTransport
    {
        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName) { }

        public void ReleaseExclusive() { }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout) =>
            new(cdb[0] != failOpcode, cdb[0] == failOpcode ? new MmcSense(4, 0x44, 0) : default, 0);

        public void Dispose() { }
    }

    private sealed class InquiryTransport(string vendor, string product, string revision) : IMmcTransport
    {
        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName) { }

        public void ReleaseExclusive() { }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            if (cdb[0] != 0x12) return new MmcResult(true, default, 0);
            dataIn.Clear();
            System.Text.Encoding.ASCII.GetBytes(vendor.PadRight(8)).CopyTo(dataIn[8..]);
            System.Text.Encoding.ASCII.GetBytes(product.PadRight(16)).CopyTo(dataIn[16..]);
            System.Text.Encoding.ASCII.GetBytes(revision.PadRight(4)).CopyTo(dataIn[32..]);
            return new MmcResult(true, default, 36);
        }

        public void Dispose() { }
    }

    private sealed class RecordingBurner : IDiscBurner
    {
        public int Calls { get; private set; }

        public CdTextBlock? LastCdText { get; private set; }

        public BurnOptions? LastOptions { get; private set; }

        public Exception? Throw { get; set; }

        public Action? OnBurn { get; set; }

        public Action<IMmcTransport>? OnBurnTransport { get; set; }

        public IReadOnlyList<BurnProgress> Progress { get; set; } = [];

        public void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText, BurnOptions o,
                         IProgress<BurnProgress> p, CancellationToken ct)
        {
            Calls++;
            LastCdText = cdText;
            LastOptions = o;
            image.TotalFrames.Should().Be((layout.LeadOutLba + 150) * DiscLayoutBuilder.FramesPerSector);
            foreach (var x in Progress) p.Report(x);
            OnBurnTransport?.Invoke(t);
            OnBurn?.Invoke();
            if (Throw is not null) throw Throw;
        }
    }

    private sealed class HookEraser : IDiscEraser
    {
        public int Count { get; private set; }

        public Action? OnErase { get; set; }

        public void QuickErase(IMmcTransport t, CancellationToken ct)
        {
            Count++;
            OnErase?.Invoke();
        }
    }

    private sealed class RecordingVerifier : IDiscVerifier
    {
        public int Calls { get; private set; }

        public CdTextVerify CdText { get; set; } = CdTextVerify.Ok;

        public int FailingSectors { get; set; }

        public int ThrowOnCall { get; set; }

        /// <summary>When set, only this verification (1-based) reports the failure; 0 = every one.</summary>
        public int FailOnCall { get; set; }

        public Exception? Error { get; set; }

        public Action? OnVerify { get; set; }

        public bool ThrowAlways { get; set; }

        public VerifyMode? LastMode { get; private set; }

        public VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                                   IProgress<BurnProgress> p, VerifyMode mode, CancellationToken ct)
        {
            Calls++;
            LastMode = mode;
            if ((ThrowAlways || Calls == ThrowOnCall) && Error is not null) throw Error;
            OnVerify?.Invoke();
            p.Report(new BurnProgress(BurnPhase.Verifying, 0.5));
            // FailOnCall: only that verification fails (with FailingSectors, or its CD-Text as a mismatch).
            var fails = FailOnCall == 0 || Calls == FailOnCall;
            var failing = fails ? FailingSectors : 0;
            var tracks = layout.Tracks.Select(tr => new TrackVerify(tr.Number, tr.Number != 1 || failing == 0,
                tr.Number == 1 ? failing : 0, 0, 0xDEADBEEF)).ToList();
            var cdTextResult = FailOnCall != 0 && !fails && CdText == CdTextVerify.Mismatch ? CdTextVerify.Ok : CdText;
            return new VerifyReport(true, cdTextResult, tracks, 6)
            {
                Mode = mode,
                TotalSectors = 1000,
                SampledSectors = mode == VerifyMode.Quick ? 190 : 1000,
            };
        }
    }

    private sealed class RecordingPrompts : IBurnPrompts
    {
        public bool EraseAnswer { get; set; }

        public bool NoCdTextAnswer { get; set; }

        public bool FirstSimulationAnswer { get; set; } = true;

        public int FirstSimulationAsked { get; private set; }

        public bool? EraseAskedInSimulation { get; private set; }

        public int EraseAsked { get; private set; }

        public int NoCdTextAsked { get; private set; }

        public Task<bool> ConfirmFirstSimulationAsync(CancellationToken ct)
        {
            FirstSimulationAsked++;
            return Task.FromResult(FirstSimulationAnswer);
        }

        public Task<bool> ConfirmEraseAsync(bool simulation, CancellationToken ct)
        {
            EraseAskedInSimulation = simulation;
            EraseAsked++;
            return Task.FromResult(EraseAnswer);
        }

        public Task<bool> ConfirmBurnWithoutCdTextAsync(CancellationToken ct)
        {
            NoCdTextAsked++;
            return Task.FromResult(NoCdTextAnswer);
        }

        public bool ContinueAnswer { get; set; } = true;

        public List<(VerifyReport? Report, string? Warning, int Copy, int Copies)> VerifyErrorAsked { get; } = [];

        /// <summary>Called when the question is asked (e.g. to read the LCD while it is open).</summary>
        public Action? OnVerifyErrorAsked { get; set; }

        public Task<bool> ContinueAfterVerifyErrorAsync(VerifyReport? report, string? warning, int copy, int copies,
                                                        CancellationToken ct)
        {
            VerifyErrorAsked.Add((report, warning, copy, copies));
            OnVerifyErrorAsked?.Invoke();
            return Task.FromResult(ContinueAnswer);
        }
    }

    private sealed class HangingPrompts : IBurnPrompts
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> ConfirmEraseAsync(bool simulation, CancellationToken ct) => new TaskCompletionSource<bool>().Task;

        public Task<bool> ConfirmBurnWithoutCdTextAsync(CancellationToken ct) => new TaskCompletionSource<bool>().Task;

        public Task<bool> ContinueAfterVerifyErrorAsync(VerifyReport? report, string? warning, int copy, int copies,
                                                        CancellationToken ct) => new TaskCompletionSource<bool>().Task;

        public Task<bool> ConfirmFirstSimulationAsync(CancellationToken ct)
        {
            Asked.TrySetResult();
            return new TaskCompletionSource<bool>().Task; // the user never answers
        }
    }

    private sealed class ListProgress(Action<LcdUpdate>? also = null) : IProgress<LcdUpdate>
    {
        private readonly List<LcdUpdate> _updates = [];

        public IReadOnlyList<LcdUpdate> Updates
        {
            get
            {
                lock (_updates) return _updates.ToList();
            }
        }

        public IReadOnlyList<LcdUpdateKind> Kinds => Updates.Select(u => u.Kind).ToList();

        public void Report(LcdUpdate value)
        {
            lock (_updates) _updates.Add(value);
            also?.Invoke(value);
        }
    }
}
