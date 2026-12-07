using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using Avalonia.Input;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using MusicBurner.Optical;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-main-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly FakeMediaInfo _media = new();
    private readonly FakeCdPlayer _player = new();
    private readonly FakeRipEngine _ripEngine = new();
    private readonly FakeReleaseLookup _lookup = new();
    private RipViewModel? _rip;

    public MainWindowViewModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "exe"));
        Localizer.Instance.Language = "en";
    }

    public void Dispose()
    {
        _rip?.Dispose();
        Localizer.Instance.Language = _previousLanguage;
        Directory.Delete(_root, recursive: true);
    }

    private async Task<MainWindowViewModel> CreateAsync(IMediaInfoProvider? provider = null)
    {
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, new FakeDriveWatcher(), new LcdViewModel(_settings),
            new ActionBarViewModel(_settings, new FakeDriveCommands()),
            new ProjectSummary("Noches de ruta", "Los Faros", DemoProject.UsedSectors, 12, 41), provider ?? _media));
        await vm.RefreshMediaAsync();
        return vm;
    }

    /// <summary>A closed audio CD (TOC lead-out read).</summary>
    private static readonly MediaInfo AudioCd =
        new(MediaKind.CdR, MediaState.Closed, -11_634, 359_843, [], true, false, false, TocLeadOutLba: 200_000);

    private static readonly DiscToc AudioToc = new([new TocTrack(1, 0, true, 9000), new TocTrack(2, 9000, true, 18000)], 18000);

    private async Task<MainWindowViewModel> CreateWithPlayerAsync(ProjectSummary? project = null,
                                                                  IDriveWatcher? watcher = null)
    {
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        _player.NextToc = AudioToc;
        var vm = NoUiContext.Create(() =>
        {
            var player = new PlayerViewModel(_player, _settings, () => Task.FromResult<IDisposable>(new NoScope()),
                                             Localizer.Instance, _ => { });
            return new MainWindowViewModel(_settings, store, watcher ?? new FakeDriveWatcher(), new LcdViewModel(_settings),
                new ActionBarViewModel(_settings, new FakeDriveCommands()),
                project ?? new ProjectSummary("Noches de ruta", "Los Faros", DemoProject.UsedSectors, 12, 41), _media,
                player: player);
        });
        await vm.RefreshMediaAsync();
        return vm;
    }

    private sealed class NoScope : IDisposable
    {
        public void Dispose() { }
    }

    /// <summary>A window with Play and Rip modes; with <paramref name="withBurner"/>, a project and a burner too.</summary>
    private async Task<MainWindowViewModel> CreateWithRipAsync(ProjectSummary? project = null, bool withBurner = false)
    {
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        _player.NextToc = AudioToc;
        _ripEngine.NextInfo = new RipDiscInfo(AudioToc, "VENDOR PRODUCT", "1.00", "VENDOR|PRODUCT");
        _settings.RipFolder = Path.Combine(_root, "Music");
        _settings.EjectWhenDone = false;
        var watcher = new FakeDriveWatcher();
        var vm = NoUiContext.Create(() =>
        {
            var player = new PlayerViewModel(_player, _settings, () => Task.FromResult<IDisposable>(new NoScope()),
                                             Localizer.Instance, _ => { });
            _rip = new RipViewModel(_ripEngine, _lookup, _settings,
                                    new RipLogFolder(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata")),
                                    () => Task.FromResult<IDisposable>(new NoScope()), Localizer.Instance, _ => { },
                                    freeSpace: _ => long.MaxValue);
            TrackListViewModel? tracks = null;
            BurnCoordinator? burner = null;
            if (withBurner)
            {
                tracks = new TrackListViewModel(new BurnProject(), _settings, new ImportService(new NoProbe()));
                burner = new BurnCoordinator(new DriveMediaSource(watcher, _media), new FakeBurner { Duration = TimeSpan.Zero },
                    new FakeEraser { Duration = TimeSpan.Zero }, new FakeVerifier { Duration = TimeSpan.Zero },
                    new FakeImageFactory(), new FakeDiscHandling(), new DriveFlags(_settings))
                {
                    FileExists = _ => true,
                };
            }

            return new MainWindowViewModel(_settings, store, watcher, new LcdViewModel(_settings),
                new ActionBarViewModel(_settings, new FakeDriveCommands()),
                project ?? new ProjectSummary("Noches de ruta", "Los Faros", DemoProject.UsedSectors, 12, 41), _media,
                tracks, burner: burner, player: player, rip: _rip);
        });
        await vm.RefreshMediaAsync();
        return vm;
    }

    private sealed class NoProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) => throw new InvalidDataException("no audio in this test");
    }

    /// <summary>The next rip waits until the test completes it, or until it is cancelled (then: Cancelled).</summary>
    private TaskCompletionSource<RipResult> HoldNextRip()
    {
        var done = new TaskCompletionSource<RipResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ripEngine.Rip = (job, _, ct) =>
        {
            ct.Register(() => done.TrySetResult(new RipResult(RipOutcome.Cancelled, [], job.LogPath, null)));
            return done.Task;
        };
        return done;
    }

    [Fact]
    public async Task Entering_rip_leaves_player_first()
    {
        var vm = await CreateWithRipAsync();
        await vm.SetModeAsync(AppMode.Play);
        _player.HoldsDrive.Should().BeTrue();
        var unloadGate = new TaskCompletionSource();
        _player.UnloadGate = unloadGate.Task;
        bool? playerUnloadedAtRipLoad = null;
        _ripEngine.OnLoad = () => playerUnloadedAtRipLoad = _player.Unloaded;

        var enter = vm.SetModeAsync(AppMode.Rip);

        vm.Mode.Should().Be(AppMode.Rip);
        vm.IsRipMode.Should().BeTrue();
        vm.IsPlayMode.Should().BeFalse();
        _ripEngine.LoadCalls.Should().Be(0, "the player still holds the drive");
        unloadGate.SetResult();
        await enter;

        playerUnloadedAtRipLoad.Should().BeTrue("the player is stopped and unloaded before the rip reads the disc");
        _ripEngine.LoadCalls.Should().Be(1);
        vm.Rip!.HasAudio.Should().BeTrue();
        vm.Lcd.IsRipFace.Should().BeTrue();
        vm.Lcd.IsPlayFace.Should().BeFalse();
        vm.Lcd.RipFace.Should().BeSameAs(vm.Rip);
        vm.ShowAudioCdHint.Should().BeFalse();

        await vm.SetModeAsync(AppMode.Play);
        vm.Lcd.IsRipFace.Should().BeFalse();
        _player.LoadCalls.Should().Be(2, "Play loads the disc again after Rip");
    }

    [Fact]
    public async Task Options_changed_in_rip_mode_reach_the_rip_bar()
    {
        var vm = await CreateWithRipAsync();
        await vm.SetModeAsync(AppMode.Rip);
        var raised = new List<string?>();
        vm.Rip!.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        _settings.RipFormat = RipFormat.Mp3;
        vm.ApplySettings();

        raised.Should().Contain(string.Empty, "format, quality and folder are read again");
        vm.Rip.IsMp3.Should().BeTrue();
    }

    [Fact]
    public async Task Rip_clicked_while_play_is_entering_waits_for_the_player_to_unload()
    {
        var vm = await CreateWithRipAsync();
        var loadGate = new TaskCompletionSource();
        _player.LoadGate = loadGate.Task;
        bool? playerUnloadedAtRipLoad = null;
        _ripEngine.OnLoad = () => playerUnloadedAtRipLoad = _player.Unloaded;

        var play = vm.SetModeAsync(AppMode.Play); // the player is still loading the disc
        var rip = vm.SetModeAsync(AppMode.Rip);
        _ripEngine.LoadCalls.Should().Be(0);
        loadGate.SetResult();
        await Task.WhenAll(play, rip);

        vm.Mode.Should().Be(AppMode.Rip);
        _player.LoadCalls.Should().Be(1);
        _ripEngine.LoadCalls.Should().Be(1);
        playerUnloadedAtRipLoad.Should().BeTrue("the rip never reads the drive while the player holds it");
        _player.HoldsDrive.Should().BeFalse();
    }

    [Fact]
    public async Task Leaving_rip_waits_for_the_cd_text_read_before_the_player_loads()
    {
        var vm = await CreateWithRipAsync();
        var cdText = new TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>();
        _ripEngine.CdTextSource = cdText;
        await vm.SetModeAsync(AppMode.Rip);
        _ripEngine.CdTextCalls.Should().Be(1, "the CD-Text read is still running");

        var play = vm.SetModeAsync(AppMode.Play);

        vm.Mode.Should().Be(AppMode.Play);
        _player.LoadCalls.Should().Be(0, "the rip's CD-Text read still uses the drive");
        play.IsCompleted.Should().BeFalse();
        cdText.SetResult(FakeRipEngine.NoCdText);
        await play;
        _player.LoadCalls.Should().Be(1);
    }

    [Fact]
    public async Task Mode_switch_and_rec_blocked_while_ripping()
    {
        var vm = await CreateWithRipAsync(withBurner: true);
        await vm.SetModeAsync(AppMode.Rip);

        (await vm.RecAsync(null)).Should().BeNull("REC is blocked in Rip mode, even with no rip running");
        vm.CanSwitchMode.Should().BeTrue();

        var done = HoldNextRip();
        var rip = vm.Rip!.RipCommand.ExecuteAsync(null);

        vm.IsRipping.Should().BeTrue();
        vm.CanSwitchMode.Should().BeFalse();
        await vm.SetModeAsync(AppMode.Burn);
        vm.Mode.Should().Be(AppMode.Rip, "the mode selector is locked while ripping");
        (await vm.RecAsync(null)).Should().BeNull();
        vm.Rip.EjectCommand.CanExecute(null).Should().BeFalse("Eject comes back with Stop");

        done.SetResult(FakeRipEngine.AllMatched(_ripEngine.LastJob!));
        await rip;

        vm.IsRipping.Should().BeFalse();
        vm.CanSwitchMode.Should().BeTrue();
        await vm.SetModeAsync(AppMode.Burn);
        vm.Mode.Should().Be(AppMode.Burn);
        (await vm.RecAsync(null)).Should().NotBeNull("in Burn mode the same window can burn");
    }

    [Fact]
    public async Task Insert_in_burn_still_switches_to_play_not_rip()
    {
        var vm = await CreateWithRipAsync(ProjectSummary.Empty);

        _media.Current = AudioCd;
        await vm.Monitor!.QueryAsync();

        vm.Mode.Should().Be(AppMode.Play, "the player's auto-switch rule is unchanged");
        _player.LoadCalls.Should().Be(1);
        _ripEngine.LoadCalls.Should().Be(0, "Rip is only entered by hand");
    }

    [Fact]
    public async Task Insert_in_rip_reloads_rip()
    {
        var vm = await CreateWithRipAsync(ProjectSummary.Empty);
        await vm.SetModeAsync(AppMode.Rip);
        _ripEngine.LoadCalls.Should().Be(1);

        _media.Current = AudioCd;
        await vm.Monitor!.QueryAsync();

        vm.Mode.Should().Be(AppMode.Rip);
        _ripEngine.LoadCalls.Should().Be(2, "a medium change in Rip mode reads the disc again");
        _player.LoadCalls.Should().Be(0);
    }

    [Fact]
    public async Task Closing_while_ripping_asks()
    {
        var vm = await CreateWithRipAsync();
        await vm.SetModeAsync(AppMode.Rip);
        vm.CloseConfirmTextKey.Should().BeNull("nothing runs: the window closes without asking");

        var done = HoldNextRip();
        var rip = vm.Rip!.RipCommand.ExecuteAsync(null);

        vm.CloseConfirmTextKey.Should().Be(vm.CloseRippingTextKey);
        vm.CloseRippingTextKey.Should().Be("CloseRippingText");
        Localizer.Instance[vm.CloseRippingTextKey].Should().Contain("rip");
        Localizer.Instance.Language = "es";
        Localizer.Instance[vm.CloseRippingTextKey].Should().Contain("ripeo");
        Localizer.Instance.Language = "en";

        await vm.StopRipAsync(); // "Yes": the rip is stopped and has ended before the window closes

        _ripEngine.RipToken.IsCancellationRequested.Should().BeTrue();
        rip.IsCompleted.Should().BeTrue();
        vm.IsRipping.Should().BeFalse();
        vm.CloseConfirmTextKey.Should().BeNull();
        (await done.Task).Outcome.Should().Be(RipOutcome.Cancelled);
    }

    [Fact]
    public async Task Closing_while_burning_asks_with_the_burn_text()
    {
        var vm = await CreateWithRipAsync();
        vm.ActionBar.IsBurning = true;

        vm.CloseConfirmTextKey.Should().Be(vm.CloseBurningTextKey);
    }

    [Fact]
    public async Task Starts_in_burn_mode()
    {
        var vm = await CreateWithPlayerAsync();

        vm.Mode.Should().Be(AppMode.Burn);
        vm.IsPlayMode.Should().BeFalse();
        vm.CanSwitchMode.Should().BeTrue();
        _player.LoadCalls.Should().Be(0);
    }

    [Fact]
    public async Task Lcd_model_carries_the_play_face()
    {
        var vm = await CreateWithPlayerAsync();
        vm.Lcd.PlayFace.Should().BeSameAs(vm.Player, "the LCD binds the Play face to its own model");
        vm.Lcd.IsPlayFace.Should().BeFalse();

        await vm.SetModeAsync(AppMode.Play);
        vm.Lcd.IsPlayFace.Should().BeTrue();

        await vm.SetModeAsync(AppMode.Burn);
        vm.Lcd.IsPlayFace.Should().BeFalse();
    }

    [Fact]
    public async Task Cannot_switch_mode_while_burning()
    {
        var vm = await CreateWithPlayerAsync();

        vm.ActionBar.IsBurning = true;
        vm.CanSwitchMode.Should().BeFalse();
        await vm.SetModeAsync(AppMode.Play);
        vm.Mode.Should().Be(AppMode.Burn);
        vm.ActionBar.IsBurning = false;
        vm.CanSwitchMode.Should().BeTrue();

        await vm.RunBusyAsync(async () =>
        {
            vm.CanSwitchMode.Should().BeFalse("a project/file operation runs");
            await vm.SetModeAsync(AppMode.Play);
        });
        vm.Mode.Should().Be(AppMode.Burn);
        _player.LoadCalls.Should().Be(0);
    }

    [Fact]
    public async Task Close_waits_for_a_running_file_operation()
    {
        var vm = await CreateWithPlayerAsync();
        vm.HasFileOperation.Should().BeFalse();
        vm.WhenFileOperationsDoneAsync().IsCompleted.Should().BeTrue("nothing runs");

        var release = new TaskCompletionSource();
        var op = vm.RunBusyAsync(() => release.Task);
        vm.HasFileOperation.Should().BeTrue();
        var done = vm.WhenFileOperationsDoneAsync();
        done.IsCompleted.Should().BeFalse("Save tags is still writing");

        release.SetResult();
        await op;
        await done.WaitAsync(TimeSpan.FromSeconds(5));
        vm.HasFileOperation.Should().BeFalse();
    }

    [Fact]
    public async Task Switch_to_play_and_back_keeps_project()
    {
        var vm = await CreateWithPlayerAsync();
        var project = vm.Project;

        await vm.SetModeAsync(AppMode.Play);

        vm.Mode.Should().Be(AppMode.Play);
        vm.IsPlayMode.Should().BeTrue();
        _player.LoadCalls.Should().Be(1, "entering Play loads the disc");
        vm.Player!.HasAudio.Should().BeTrue();

        await vm.SetModeAsync(AppMode.Burn);

        vm.Mode.Should().Be(AppMode.Burn);
        _player.Unloaded.Should().BeTrue("leaving Play stops and unloads");
        vm.Project.Should().BeSameAs(project);
    }

    [Fact]
    public async Task Audio_cd_inserted_with_empty_project_switches_to_play()
    {
        var vm = await CreateWithPlayerAsync(ProjectSummary.Empty);

        _media.Current = AudioCd;
        await vm.Monitor!.QueryAsync();

        vm.Mode.Should().Be(AppMode.Play);
        _player.LoadCalls.Should().Be(1);
        vm.ShowAudioCdHint.Should().BeFalse();
    }

    [Fact]
    public async Task Audio_cd_present_at_start_stays_in_burn()
    {
        _media.Current = AudioCd;

        var vm = await CreateWithPlayerAsync(ProjectSummary.Empty);
        await vm.Monitor!.QueryAsync();
        await vm.Monitor.PollOnceAsync();

        vm.Mode.Should().Be(AppMode.Burn, "the first reading is not an insert: the app starts and stays in Burn");
        _player.LoadCalls.Should().Be(0);
    }

    [Fact]
    public async Task Drive_change_to_an_audio_cd_does_not_switch()
    {
        var a = new DriveId("drive-a", "E: Writer A");
        var b = new DriveId("drive-b", "F: Writer B");
        _settings.DriveId = a.Id;
        var vm = await CreateWithPlayerAsync(ProjectSummary.Empty, new FakeDriveWatcher(a, b));
        vm.CurrentDrive.Should().Be(a);

        _media.Current = AudioCd;
        _settings.DriveId = b.Id;
        await vm.Monitor!.QueryAsync();

        vm.CurrentDrive.Should().Be(b);
        vm.Mode.Should().Be(AppMode.Burn, "choosing another drive is not inserting a disc");
        _player.LoadCalls.Should().Be(0);
    }

    [Fact]
    public async Task Rapid_switches_end_in_burn_with_the_player_unloaded()
    {
        var vm = await CreateWithPlayerAsync();
        var gate = new TaskCompletionSource();
        _player.UnloadGate = gate.Task;

        var t1 = vm.SetModeAsync(AppMode.Play);
        var t2 = vm.SetModeAsync(AppMode.Burn); // leave held: the player is still releasing the drive
        var t3 = vm.SetModeAsync(AppMode.Play);
        var t4 = vm.SetModeAsync(AppMode.Burn);
        t2.IsCompleted.Should().BeFalse();
        gate.SetResult();
        await Task.WhenAll(t1, t2, t3, t4);

        vm.Mode.Should().Be(AppMode.Burn);
        _player.HoldsDrive.Should().BeFalse("the player is never left loaded in Burn mode");
        _player.State.Should().Be(PlayerState.NoDisc);
    }

    [Fact]
    public async Task Audio_cd_inserted_with_project_shows_hint_only()
    {
        var vm = await CreateWithPlayerAsync();
        vm.ShowAudioCdHint.Should().BeFalse("the blank disc is not an audio CD");

        _media.Current = AudioCd;
        await vm.Monitor!.QueryAsync();

        vm.Mode.Should().Be(AppMode.Burn);
        vm.ShowAudioCdHint.Should().BeTrue();
        vm.Lcd.AudioCdHint.Should().BeTrue("the LCD shows the hint");
        _player.LoadCalls.Should().Be(0);

        await vm.SetModeAsync(AppMode.Play);
        vm.ShowAudioCdHint.Should().BeFalse("only in Burn mode");
        vm.Lcd.AudioCdHint.Should().BeFalse();
    }

    [Fact]
    public async Task Media_changed_in_play_mode_reloads_the_player()
    {
        var vm = await CreateWithPlayerAsync();
        await vm.SetModeAsync(AppMode.Play);

        _media.Current = AudioCd;
        await vm.Monitor!.QueryAsync();

        _player.LoadCalls.Should().Be(2);
        vm.Mode.Should().Be(AppMode.Play);
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, true, false)]
    public async Task Offer_listen_now_only_when_eject_off_and_verified(bool eject, bool verifyOk, bool testWrite, bool offer)
    {
        var vm = await CreateWithPlayerAsync();
        _settings.EjectWhenDone = eject;
        _settings.TestWrite = testWrite;
        var report = new VerifyReport(verifyOk, CdTextVerify.Ok, [], 0);

        vm.ShouldOfferListenNow(new BurnOutcome(BurnResult.Success) { Reports = [report] }).Should().Be(offer);
        vm.ShouldOfferListenNow(new BurnOutcome(BurnResult.Failed) { Reports = [report] }).Should().BeFalse();
        vm.ShouldOfferListenNow(new BurnOutcome(BurnResult.Cancelled)).Should().BeFalse();
    }

    [Fact]
    public async Task Offer_listen_now_without_verification()
    {
        var vm = await CreateWithPlayerAsync();
        _settings.EjectWhenDone = false;

        vm.ShouldOfferListenNow(new BurnOutcome(BurnResult.Success)).Should().BeTrue("nothing was verified");
    }

    [Fact]
    public async Task Listen_now_switches_to_play_and_plays_track_1()
    {
        var vm = await CreateWithPlayerAsync();

        await vm.ListenNowAsync();

        vm.Mode.Should().Be(AppMode.Play);
        _player.PlayedTracks.Should().Equal(1);
    }

    [Fact]
    public async Task Play_shortcuts_only_in_play_mode_and_outside_text_boxes()
    {
        var vm = await CreateWithPlayerAsync();
        vm.PlayShortcut(Key.Space, KeyModifiers.None, textInputFocused: false).Should().BeNull("Burn mode");

        await vm.SetModeAsync(AppMode.Play);

        vm.PlayShortcut(Key.Space, KeyModifiers.None, false).Should().BeSameAs(vm.Player!.PlayPauseCommand);
        vm.PlayShortcut(Key.Left, KeyModifiers.Control, false).Should().BeSameAs(vm.Player.PreviousCommand);
        vm.PlayShortcut(Key.Right, KeyModifiers.Control, false).Should().BeSameAs(vm.Player.NextCommand);
        vm.PlayShortcut(Key.Space, KeyModifiers.None, textInputFocused: true).Should().BeNull();
        vm.PlayShortcut(Key.Left, KeyModifiers.None, false).Should().BeNull();
        vm.PlayShortcut(Key.Space, KeyModifiers.Control, false).Should().BeNull();
    }

    [Fact]
    public async Task CancelConfirmText_PhaseAware()
    {
        var vm = await CreateAsync();

        vm.Lcd.ShowRec(0.5, 16);
        vm.CancelConfirmTextKey.Should().Be("CancelConfirmText");
        vm.CloseBurningTextKey.Should().Be("CloseBurningText");

        foreach (var verifying in new Action[] { () => vm.Lcd.ShowVerify(0.3), () => vm.Lcd.ShowCloseTray(), () => vm.Lcd.ShowVerifyResult(2) })
        {
            verifying();
            vm.CancelConfirmTextKey.Should().Be("CancelConfirmTextVerify");
            vm.CloseBurningTextKey.Should().Be("CloseVerifyingText");
        }

        Localizer.Instance.Language = "es";
        Localizer.Instance[vm.CancelConfirmTextKey].Should().Contain("ya está grabado");
        Localizer.Instance["CancelConfirmText"].Should().Contain("CD-R");
        Localizer.Instance.Language = "en";
        Localizer.Instance[vm.CancelConfirmTextKey].Should().Contain("already written");
    }

    [Fact]
    public async Task LcdCopies_WritesAndSavesSettings_InSyncWithOptions()
    {
        _settings.Copies = 2;
        var vm = await CreateAsync();
        vm.Lcd.Copies.Should().Be(2, "the LCD field starts from the saved value");

        vm.Lcd.IncrementCopies();

        _settings.Copies.Should().Be(3);
        new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata")).Load().Copies
            .Should().Be(3, "the LCD field is persisted");
        using (var options = vm.CreateOptions())
        {
            options.Copies.Should().Be(3, "Options shows the value set on the LCD");
            options.Copies = 7;
        }

        vm.Lcd.Copies.Should().Be(7, "a change in Options reaches the LCD");
        vm.Lcd.CopiesText.Should().Be("COPIES 07");
    }

    [Fact]
    public async Task LcdCopies_LockedAndSpinnerOn_WhileBurning()
    {
        _settings.Copies = 3;
        var vm = await CreateAsync();
        vm.Lcd.IsOperationActive.Should().BeFalse("no spinning CD when idle");

        vm.ActionBar.IsBurning = true;

        vm.Lcd.IsOperationActive.Should().BeTrue("the CD spins while a disc operation runs");
        vm.Lcd.CanEditCopies.Should().BeFalse();
        vm.Lcd.IncrementCopies();
        _settings.Copies.Should().Be(3);
        new LcdUpdate(LcdUpdateKind.Copy, N: 2, Total: 3).ApplyTo(vm.Lcd);
        vm.Lcd.CopiesText.Should().Be("COPY 2/3");

        vm.ActionBar.IsBurning = false;
        vm.Lcd.IsOperationActive.Should().BeFalse();
        vm.Lcd.CanEditCopies.Should().BeTrue();
        vm.Lcd.CopiesText.Should().Be("COPIES 03");
    }

    [Fact]
    public async Task EjectWhenDone_DefaultOn_ToggleWritesAndSavesSettings()
    {
        var vm = await CreateAsync();
        vm.ActionBar.EjectWhenDone.Should().BeTrue("on by default");

        vm.ActionBar.EjectWhenDone = false;

        _settings.EjectWhenDone.Should().BeFalse();
        var reloaded = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata")).Load();
        reloaded.EjectWhenDone.Should().BeFalse("the toggle is persisted");
        new ActionBarViewModel(reloaded).EjectWhenDone.Should().BeFalse("the bar starts from the saved value");
    }

    [Fact]
    public async Task Options_DefaultSpeedChange_ReachesActionBarAndLcd()
    {
        var vm = await CreateAsync();
        vm.ActionBar.SelectedSpeedX.Should().Be(16);

        using var options = vm.CreateOptions();
        options.SpeedX = 10;

        vm.ActionBar.SelectedSpeedX.Should().Be(10);
        vm.ActionBar.SelectedSpeed!.Value.LabelKey.Should().Be(SpeedOption.RecommendedKey);
        vm.Lcd.SpeedX.Should().Be(10);
        vm.Lcd.StatusLine.Should().EndWith("· 10x");
    }

    [Fact]
    public async Task UserSpeedPick_KeptWhenMediumIsReread()
    {
        var vm = await CreateAsync();
        vm.ActionBar.SelectedSpeed = vm.ActionBar.Speeds.Single(s => s.Value.X == 24);

        await vm.RefreshMediaAsync();

        vm.ActionBar.SelectedSpeedX.Should().Be(24);
        vm.Lcd.SpeedX.Should().Be(24);
    }

    [Fact]
    public async Task DriveStatus_ReadyOnlyForUsableBlank()
    {
        var vm = await CreateAsync();
        vm.DriveStatus.Should().Be("F: GU90N · ready");
        vm.ActionBar.CanRecord.Should().BeTrue();

        _media.Current = FakeMediaInfo.BlankCdR80 with { State = MediaState.Closed };
        await vm.RefreshMediaAsync();
        vm.DriveStatus.Should().Be("F: GU90N · disc not writable");
        vm.ActionBar.CanRecord.Should().BeFalse();
    }

    [Fact]
    public async Task MediumQueryThrows_TreatedAsNoDisc()
    {
        var vm = await CreateAsync(new ThrowingProvider());

        vm.Media.Should().BeNull();
        vm.Lcd.State.Should().Be(LcdState.NoDisc);
        vm.DriveStatus.Should().Be("F: GU90N · no disc");
    }

    [Fact]
    public async Task DriveArrivingLate_ShownAlthoughThePollRepeatsBeforeTheUiRuns()
    {
        // Real mode: the IMAPI2 watcher arrives after the window was built, so the first reading has no drive. The
        // monitor announces the drive on a worker thread; before the UI queue runs that event, the 2 s poll reads the
        // same drive and medium again. The window must still show the drive (it used to stay at "no recorder" for
        // good: the event was judged stale and no later poll raised another).
        var drive = new DriveId("imapi-f", "F: GU90N");
        var watcher = new SilentWatcher();
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        using var monitor = new DriveMonitor(new DriveMediaSource(watcher, _media), _settings);
        var ui = new QueueContext();
        var previous = SynchronizationContext.Current;
        MainWindowViewModel vm;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            vm = new MainWindowViewModel(_settings, store, watcher, new LcdViewModel(_settings),
                new ActionBarViewModel(_settings, new FakeDriveCommands()), ProjectSummary.Empty, monitor: monitor);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await monitor.QueryAsync();
        ui.RunAll();
        vm.CurrentDrive.Should().BeNull();

        watcher.List = [drive];
        await monitor.QueryAsync(); // the drive appears: MediaChanged is queued to the UI
        await monitor.QueryAsync(); // the next poll, same drive and medium
        ui.RunAll();
        await monitor.QueryAsync(); // later polls change nothing
        ui.RunAll();

        vm.CurrentDrive.Should().Be(drive);
        vm.DriveStatus.Should().Be("F: GU90N · ready");
        vm.Lcd.DriveName.Should().NotBeNull();
    }

    [Fact]
    public async Task DriveMonitor_UnchangedReading_KeepsTheAnnouncedSnapshot()
    {
        using var monitor = new DriveMonitor(new DriveMediaSource(new FakeDriveWatcher(), _media), _settings);
        MediaSnapshot? announced = null;
        monitor.MediaChanged += (_, s) => announced = s;

        var first = await monitor.QueryAsync();
        var again = await monitor.QueryAsync();

        again.Should().BeSameAs(first);
        monitor.Last.Should().BeSameAs(announced);
    }

    /// <summary>Drive list that changes without raising DrivesChanged (the event can precede the window's subscription).</summary>
    private sealed class SilentWatcher : IDriveWatcher
    {
        public IReadOnlyList<DriveId> List { get; set; } = [];

        public IReadOnlyList<DriveId> Drives => List;

        public event EventHandler? DrivesChanged
        {
            add { }
            remove { }
        }

        public IMmcTransport Open(DriveId id) => new FakeMmcTransport();
    }

    /// <summary>UI context whose posts run only when the test pumps them.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void RunAll()
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                while (_queue.TryDequeue(out var job)) job.Item1(job.Item2);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private sealed class ThrowingProvider : IMediaInfoProvider
    {
        public MediaInfo Query(IMmcTransport t) => throw new InvalidOperationException("drive went away");
    }
}
