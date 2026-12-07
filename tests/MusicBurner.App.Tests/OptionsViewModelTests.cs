using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Optical;

namespace MusicBurner.App.Tests;

public sealed class OptionsViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-options-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;

    public OptionsViewModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "exe"));
        _store = new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata"));
        _settings = new AppSettings(CultureInfo.InvariantCulture);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private AppSettings Reload() => new SettingsStore(Path.Combine(_root, "exe"), Path.Combine(_root, "appdata")).Load();

    [Fact]
    public void Options_ResetColors_RestoresDefaults()
    {
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());
        vm.PickLcdColorCommand.Execute("#4DFF88");
        vm.AccentColor = "#2a6fd1";
        _settings.LcdColor.Should().Be("#4DFF88");
        _settings.AccentColor.Should().Be("#2A6FD1");
        vm.LcdSwatches.Single(s => s.IsSelected).Hex.Should().Be("#4DFF88");

        vm.ResetColorsCommand.Execute(null);

        _settings.LcdColor.Should().Be("#FF3B2F");
        _settings.AccentColor.Should().Be("#D4281C");
        vm.LcdSwatches.Single(s => s.IsSelected).Hex.Should().Be("#FF3B2F");
        vm.AccentSwatches.Single(s => s.IsSelected).Hex.Should().Be("#D4281C");
        Reload().LcdColor.Should().Be("#FF3B2F");
    }

    [Fact]
    public void Options_InvalidCustomColor_Ignored()
    {
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());

        vm.LcdColor = "#12";

        _settings.LcdColor.Should().Be("#FF3B2F");
        vm.LcdSwatches.Single(s => s.IsSelected).Hex.Should().Be("#FF3B2F", "the effective color is unchanged");
        File.Exists(_store.PortablePath).Should().BeFalse();
    }

    [Fact]
    public void Options_ThemeChange_PersistsToSettings()
    {
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());
        var appearance = 0;
        vm.AppearanceChanged += (_, _) => appearance++;
        vm.IsDarkTheme.Should().BeTrue();

        vm.IsLightTheme = true;

        _settings.Theme.Should().Be(AppTheme.Light);
        vm.IsDarkTheme.Should().BeFalse();
        appearance.Should().Be(1);
        Reload().Theme.Should().Be(AppTheme.Light);
    }

    [Fact]
    public void Options_TwoDrives_ShowsDriveSelector_SelectionPersists()
    {
        var f = new DriveId("f", "F: GU90N");
        var g = new DriveId("g", "G: ASUS");
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher(f, g));
        var changed = 0;
        vm.SettingsChanged += (_, _) => changed++;

        vm.ShowDriveSelector.Should().BeTrue();
        vm.SelectedDrive.Should().Be(f);
        vm.SelectedDrive = g;

        _settings.DriveId.Should().Be("g");
        changed.Should().Be(1);
        Reload().DriveId.Should().Be("g");

        using var single = new OptionsViewModel(new AppSettings(CultureInfo.InvariantCulture), _store, new FakeDriveWatcher(f));
        single.ShowDriveSelector.Should().BeFalse();
    }

    [Fact]
    public void Options_BurnCdTextAndMetadata_WriteSettings()
    {
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());

        vm.SpeedX = 24;
        vm.PauseSeconds = 2;
        vm.InitialSilenceSeconds = 5;
        vm.SelectedReplayGain = vm.ReplayGainModes.Single(c => c.Value == ReplayGainMode.Album);
        vm.TestWrite = true;
        vm.Copies = 3;
        vm.SelectedVerifyMode = vm.VerifyModes.Single(c => c.Value == VerifyMode.Quick);
        vm.Verify = false;
        vm.SelectedCdTextLanguage = vm.CdTextLanguageChoices.Single(c => c.Value == 0x09);
        vm.IsLatin1 = false;
        vm.ExtraDefault = true;
        vm.SelectedLanguage = vm.Languages.Single(c => c.Value == "es");

        var s = Reload();
        s.SpeedX.Should().Be(24);
        s.PauseSectors.Should().Be(150);
        s.InitialSilenceSectors.Should().Be(375);
        s.ReplayGain.Should().Be(ReplayGainMode.Album);
        s.TestWrite.Should().BeTrue();
        s.Copies.Should().Be(3);
        s.Verify.Should().BeFalse();
        s.VerifyMode.Should().Be(VerifyMode.Quick);
        s.CdTextLanguage.Should().Be(0x09);
        s.AsciiOnly.Should().BeTrue();
        s.ExtraDefault.Should().BeTrue();
        s.UiLanguage.Should().Be("es");
    }

    [Fact]
    public void Options_Load_ReflectsSettings_WithoutSaving()
    {
        _settings.Theme = AppTheme.Light;
        _settings.InitialSilenceSectors = 150;
        _settings.CdTextLanguage = 0x42; // not in the list: shown as a raw code

        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());

        vm.IsLightTheme.Should().BeTrue();
        vm.InitialSilenceSeconds.Should().Be(2);
        vm.SelectedCdTextLanguage!.Value.Should().Be(0x42);
        vm.SelectedCdTextLanguage.Label.Should().Be("0x42");
        vm.SelectedVerifyMode!.Value.Should().Be(VerifyMode.Full, "full verification is the default");
        vm.VerifyModes.Select(c => c.Label).Should().Equal("Full", "Quick (sampling)");
        File.Exists(_store.PortablePath).Should().BeFalse("opening Options must not write the file");
    }

    [Fact]
    public void Options_player_seconds_persist_and_raise_settings_changed()
    {
        using var vm = new OptionsViewModel(_settings, _store, new FakeDriveWatcher());
        var changed = 0;
        vm.SettingsChanged += (_, _) => changed++;
        vm.IntroScanSeconds.Should().Be(10);
        vm.AcrossChangeSeconds.Should().Be(5);
        vm.IntroScanChoices.Should().Equal(Enumerable.Range(3, 28));
        vm.AcrossChangeChoices.Should().Equal(Enumerable.Range(2, 14));

        vm.IntroScanSeconds = 15;
        vm.AcrossChangeSeconds = 99;

        _settings.IntroScanSeconds.Should().Be(15);
        _settings.AcrossChangeSeconds.Should().Be(15, "clamped to 2–15");
        changed.Should().Be(2);
        var s = Reload();
        s.IntroScanSeconds.Should().Be(15);
        s.AcrossChangeSeconds.Should().Be(15);
    }
}
