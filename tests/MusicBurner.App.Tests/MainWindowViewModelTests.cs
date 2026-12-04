using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Optical;

namespace MusicBurner.App.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-main-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly FakeMediaInfo _media = new();

    public MainWindowViewModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "exe"));
        Localizer.Instance.Language = "en";
    }

    public void Dispose()
    {
        Localizer.Instance.Language = _previousLanguage;
        Directory.Delete(_root, recursive: true);
    }

    private async Task<MainWindowViewModel> CreateAsync(IMediaInfoProvider? provider = null)
    {
        var store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        var vm = new MainWindowViewModel(_settings, store, new FakeDriveWatcher(), new LcdViewModel(_settings),
            new ActionBarViewModel(_settings, new FakeDriveCommands()),
            new ProjectSummary("Noches de ruta", "Los Faros", DemoProject.UsedSectors, 12, 41), provider ?? _media);
        await vm.RefreshMediaAsync();
        return vm;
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

    private sealed class ThrowingProvider : IMediaInfoProvider
    {
        public MediaInfo Query(IMmcTransport t) => throw new InvalidOperationException("drive went away");
    }
}
