using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Localization;
using MusicBurner.App.Platform;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;

namespace MusicBurner.App.Tests;

/// <summary>T17 fix round 1: busy gate (REC/eject vs Open, New, Save tags, Locate), deferred watcher, drive label.</summary>
public sealed class BusyGateAndWatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-busy-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture) { Verify = false };
    private readonly FakeMediaInfo _media = new();
    private readonly CountingBurner _burner = new();

    public BusyGateAndWatcherTests()
    {
        Directory.CreateDirectory(_root);
        Localizer.Instance.Language = "en";
        SynchronizationContext.SetSynchronizationContext(null);
    }

    public void Dispose()
    {
        Localizer.Instance.Language = _previousLanguage;
        Directory.Delete(_root, recursive: true);
    }

    private (MainWindowViewModel Vm, TrackListViewModel Tracks) Create(IAudioProbe probe, TagSaveService? tags = null,
                                                                      PlayerViewModel? player = null)
    {
        var watcher = new FakeDriveWatcher();
        var flags = new DriveFlags(_settings);
        var source = new DriveMediaSource(watcher, _media);
        var coordinator = new BurnCoordinator(source, _burner, new FakeEraser { Duration = TimeSpan.Zero },
            new FakeVerifier { Duration = TimeSpan.Zero }, new FakeImageFactory(), new FakeDiscHandling(), flags)
        {
            FileExists = _ => true,
        };
        var importer = new ImportService(probe, _ => throw new InvalidDataException());
        var p = new BurnProject();
        for (var i = 0; i < 3; i++)
        {
            var t = new TrackItem { SourcePath = Path.Combine(_root, $"{i}.flac"), SourceFrames = 44100 * 200 };
            t.Own[CdTextField.Title] = "T" + i;
            p.Tracks.Add(t);
        }

        var tracks = new TrackListViewModel(p, _settings, importer);
        var session = new ProjectSession(tracks, _settings, importer);
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "app"));
        var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, watcher, new LcdViewModel(_settings),
            new ActionBarViewModel(_settings, new FakeDriveCommands()), ProjectSummary.Empty, _media, tracks,
            burner: coordinator, flags: flags, session: session, tagSaver: tags, player: player));
        return (vm, tracks);
    }

    private static void AssertGated(MainWindowViewModel vm, TrackListViewModel tracks)
    {
        vm.IsBusy.Should().BeTrue();
        vm.ActionBar.RecCommand.CanExecute(null).Should().BeFalse();
        vm.ActionBar.EjectCommand.CanExecute(null).Should().BeFalse();
        vm.RecAsync(null).Result.Should().BeNull("REC does nothing while busy");
    }

    [Fact]
    public async Task Rec_WaitsForThePlayerToReleaseTheDrive()
    {
        var fake = new FakeCdPlayer { NextToc = new MusicBurner.Optical.Play.DiscToc([new MusicBurner.Optical.Play.TocTrack(1, 0, true, 9000)], 9000) };
        using var player = NoUiContext.Create(() => new PlayerViewModel(fake, _settings,
            () => Task.FromResult<IDisposable>(new NoScope()), Localizer.Instance, _ => { }));
        var (vm, _) = Create(new GatedProbe(), player: player);
        await vm.RefreshMediaAsync();
        await vm.SetModeAsync(AppMode.Play);
        var gate = new TaskCompletionSource();
        fake.UnloadGate = gate.Task;

        var leave = vm.SetModeAsync(AppMode.Burn);
        var rec = vm.RecAsync(null);
        await Task.Delay(200);

        leave.IsCompleted.Should().BeFalse("the player is still releasing the drive");
        rec.IsCompleted.Should().BeFalse("REC waits for the player");
        _burner.Calls.Should().Be(0, "nothing of the burn reaches the drive before the player released it");
        vm.CanSwitchMode.Should().BeFalse("the run has started: the mode is locked");

        gate.SetResult();
        await leave;
        var outcome = await rec;

        outcome.Should().NotBeNull();
        _burner.Calls.Should().Be(1);
        fake.HoldsDrive.Should().BeFalse();
    }

    private sealed class NoScope : IDisposable
    {
        public void Dispose() { }
    }

    [Fact]
    public async Task Rec_DuringOpen_IsGated()
    {
        var probe = new GatedProbe();
        var (vm, tracks) = Create(probe);
        await vm.RefreshMediaAsync();
        var file = Path.Combine(_root, "p.mbproj");
        foreach (var t in tracks.Project.Tracks) File.WriteAllText(t.SourcePath, "x");
        vm.Session!.Save(file);
        vm.ActionBar.RecCommand.CanExecute(null).Should().BeTrue();

        var open = vm.OpenProjectAsync(file);
        probe.Entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

        AssertGated(vm, tracks);
        tracks.IsLocked.Should().BeTrue("editing is locked during Open");

        probe.Release.Set();
        (await open).Should().BeTrue();
        vm.IsBusy.Should().BeFalse();
        tracks.IsLocked.Should().BeFalse();
        vm.ActionBar.RecCommand.CanExecute(null).Should().BeTrue();
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Rec_DuringSaveTags_IsGated()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var tags = new TagSaveService((_, _, _, _) =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        var (vm, tracks) = Create(new GatedProbe(), tags);
        foreach (var t in tracks.Project.Tracks) File.WriteAllText(t.SourcePath, "x");
        await vm.RefreshMediaAsync();

        var save = vm.SaveTagsAsync();
        entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

        AssertGated(vm, tracks);
        (await vm.OpenProjectAsync(Path.Combine(_root, "x.mbproj"))).Should().BeFalse("one busy operation at a time");

        release.Set();
        (await save)!.Saved.Should().Be(3);
        vm.IsBusy.Should().BeFalse();
        vm.ActionBar.RecCommand.CanExecute(null).Should().BeTrue();
        _burner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Rec_DuringLocate_IsGated()
    {
        var probe = new GatedProbe();
        var (vm, tracks) = Create(probe);
        await vm.RefreshMediaAsync();
        var found = Path.Combine(_root, "found.flac");
        File.WriteAllText(found, "x");

        var locate = tracks.RelinkAsync(tracks.Rows[0], found);
        probe.Entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

        vm.IsBusy.Should().BeTrue();
        vm.ActionBar.RecCommand.CanExecute(null).Should().BeFalse();
        (await vm.RecAsync(null)).Should().BeNull();

        probe.Release.Set();
        await locate;
        vm.IsBusy.Should().BeFalse();
    }

    // ---------------------------------------------------------------- deferred watcher

    [Fact]
    public async Task DeferredWatcher_StartsEmpty_SwapsInAndRaisesDrivesChanged()
    {
        using var release = new ManualResetEventSlim();
        var real = new FakeDriveWatcher();
        using var w = new DeferredDriveWatcher(() =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return real;
        });
        var raised = 0;
        w.DrivesChanged += (_, _) => raised++;

        w.Drives.Should().BeEmpty();
        var open = () => w.Open(new DriveId("demo-f", "F: GU90N"));
        open.Should().Throw<OpticalException>();

        release.Set();
        await w.Ready;

        w.Drives.Should().ContainSingle().Which.DisplayName.Should().Be("F: GU90N");
        raised.Should().Be(1);
        real.SetDrives(new DriveId("g", "G: X"));
        raised.Should().Be(2, "the real watcher's events are forwarded");
        w.Drives.Single().Id.Should().Be("g");
    }

    [Fact]
    public async Task DeferredWatcher_ArrivingAfterDispose_IsDisposed()
    {
        using var release = new ManualResetEventSlim();
        var real = new DisposableWatcher();
        var w = new DeferredDriveWatcher(() =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return real;
        });
        var raised = 0;
        w.DrivesChanged += (_, _) => raised++;

        w.Dispose();
        release.Set();
        await w.Ready;

        real.Disposed.Should().BeTrue();
        w.Drives.Should().BeEmpty();
        raised.Should().Be(0);
    }

    [Fact]
    public async Task DeferredWatcher_FactoryFails_StaysEmpty()
    {
        using var w = new DeferredDriveWatcher(() => throw new InvalidOperationException("IMAPI2 missing"));
        await w.Ready;
        w.Drives.Should().BeEmpty();
    }

    [Fact]
    public async Task DeferredWatcher_Disposes_AttachedWatcher()
    {
        var real = new DisposableWatcher();
        var w = new DeferredDriveWatcher(() => real);
        await w.Ready;

        w.Dispose();

        real.Disposed.Should().BeTrue();
    }

    // ---------------------------------------------------------------- drive label

    [Theory]
    [InlineData(@"HL-DT-ST DVD+-RW GU90N (F:\)", "F: GU90N")]
    [InlineData("HL-DT-ST DVD+-RW GU90N (F:)", "F: GU90N")]
    [InlineData("F: GU90N", "F: GU90N")]
    [InlineData(@"(E:\)", "E:")]
    public void DriveLabel_ShortForm(string display, string expected) => DriveLabel.Short(display).Should().Be(expected);

    [Fact]
    public async Task LcdAndStatus_UseShortDriveLabel()
    {
        var watcher = new FakeDriveWatcher(new DriveId("x", @"HL-DT-ST DVD+-RW GU90N (F:\)"));
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "app"));
        var vm = NoUiContext.Create(() => new MainWindowViewModel(_settings, store, watcher, new LcdViewModel(_settings),
            new ActionBarViewModel(_settings), ProjectSummary.Empty, _media));
        await vm.RefreshMediaAsync();

        vm.Lcd.StatusLine.Should().StartWith("F: GU90N · CD-R");
        vm.DriveStatus.Should().StartWith("F: GU90N · ");
    }

    [Fact]
    public void DriveFlags_IdentityFromInquiry()
    {
        var inq = new byte[36];
        System.Text.Encoding.ASCII.GetBytes("HL-DT-STDVD+-RW GU90N   A1C2").CopyTo(inq, 8);
        DriveIdentity.Parse(inq)!.FullKey.Should().Be("HL-DT-ST|DVD+-RW GU90N|A1C2");
        DriveIdentity.Parse(new byte[36]).Should().BeNull();
        DriveIdentity.Parse([]).Should().BeNull();
    }

    [Fact]
    public void DriveFlags_ModelKey_SharedByEveryFirmware_ImapiIdUntilKnown()
    {
        var flags = new DriveFlags(new AppSettings());
        var drive = new DriveId("imapi-1", "GU90N (F:)");

        flags.ModelKeyOf(drive).Should().Be("id:imapi-1");
        flags.Learn(drive, new DriveIdentity("HL-DT-ST", "DVD+-RW GU90N", "A1C2"));

        flags.ModelKeyOf(drive).Should().Be("HL-DT-ST|DVD+-RW GU90N");
        flags.IdentityOf(drive).Should().Be("HL-DT-ST|DVD+-RW GU90N|A1C2");
    }

    // ---------------------------------------------------------------- fakes

    private sealed class GatedProbe : IAudioProbe
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public AudioInfo Probe(string path)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
            return new AudioInfo(44100 * 200, "FLAC");
        }
    }

    private sealed class DisposableWatcher : IDriveWatcher, IDisposable
    {
        public bool Disposed { get; private set; }

        public IReadOnlyList<DriveId> Drives { get; } = [new DriveId("d", "D: X")];

        public event EventHandler? DrivesChanged
        {
            add { }
            remove { }
        }

        public IMmcTransport Open(DriveId id) => new FakeMmcTransport();

        public void Dispose() => Disposed = true;
    }

    private sealed class CountingBurner : IDiscBurner
    {
        public int Calls { get; private set; }

        public void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText, BurnOptions o,
                         IProgress<BurnProgress> p, CancellationToken ct) => Calls++;
    }
}
