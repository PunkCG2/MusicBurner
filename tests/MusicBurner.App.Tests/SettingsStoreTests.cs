using System.Globalization;
using MusicBurner.App.Settings;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;

namespace MusicBurner.App.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-settings-" + Guid.NewGuid().ToString("N"));
    private readonly string _exeDir;
    private readonly string _appData;

    public SettingsStoreTests()
    {
        _exeDir = Path.Combine(_root, "exe");
        _appData = Path.Combine(_root, "appdata", "MusicBurner");
        Directory.CreateDirectory(_exeDir);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Load_NoFile_ReturnsDefaults()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-AR");
            var s = new SettingsStore(_exeDir, _appData).Load();

            s.Theme.Should().Be(AppTheme.Dark);
            s.LcdColor.Should().Be("#FF3B2F");
            s.AccentColor.Should().Be("#D4281C");
            s.UiLanguage.Should().Be("es");
            s.SpeedX.Should().Be(16);
            s.PauseSectors.Should().Be(0);
            s.InitialSilenceSectors.Should().Be(225);
            s.ReplayGain.Should().Be(ReplayGainMode.Off);
            s.TestWrite.Should().BeFalse();
            s.Copies.Should().Be(1);
            s.Verify.Should().BeTrue();
            s.VerifyMode.Should().Be(VerifyMode.Full);
            s.CdTextLanguage.Should().Be(0x0A);
            s.AsciiOnly.Should().BeFalse();

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            new SettingsStore(_exeDir, _appData).Load().UiLanguage.Should().Be("en");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Save_ExeDirReadOnly_FallsBackToAppData()
    {
        var store = new SettingsStore(_exeDir, _appData);
        File.WriteAllText(store.PortablePath, "{}");
        File.SetAttributes(store.PortablePath, FileAttributes.ReadOnly);

        var settings = store.Load();
        settings.Theme = AppTheme.Light;
        store.Save(settings);

        store.UsingFallback.Should().BeTrue();
        File.Exists(store.FallbackPath).Should().BeTrue();
        File.ReadAllText(store.PortablePath).Should().Be("{}");
        new SettingsStore(_exeDir, _appData).Load().Theme.Should().Be(AppTheme.Light);
    }

    [Fact]
    public void Save_ExeDirWritable_WritesPortableFile_RoundTrips()
    {
        var store = new SettingsStore(_exeDir, _appData);
        var settings = store.Load();
        settings.LcdColor = "#4DFF88";
        settings.Copies = 3;
        settings.VerifyMode = VerifyMode.Quick;
        store.Save(settings);

        store.UsingFallback.Should().BeFalse();
        File.Exists(store.PortablePath).Should().BeTrue();
        Directory.Exists(_appData).Should().BeFalse();
        var loaded = new SettingsStore(_exeDir, _appData).Load();
        loaded.LcdColor.Should().Be("#4DFF88");
        loaded.Copies.Should().Be(3);
        loaded.VerifyMode.Should().Be(VerifyMode.Quick);
    }

    [Fact]
    public void Load_CorruptValues_AreSanitized()
    {
        var store = new SettingsStore(_exeDir, _appData);
        File.WriteAllText(store.PortablePath,
            """{ "LcdColor": "red", "UiLanguage": "es-MX", "Copies": 0, "Theme": 7, "ReplayGain": 42, "VerifyMode": 9 }""");

        var s = store.Load();

        s.LcdColor.Should().Be("#FF3B2F");
        s.UiLanguage.Should().Be("es");
        s.Copies.Should().Be(1);
        s.Theme.Should().Be(AppTheme.Dark);
        s.ReplayGain.Should().Be(ReplayGainMode.Off);
        s.VerifyMode.Should().Be(VerifyMode.Full);
    }

    [Fact]
    public void Load_NullDriveLists_BecomeEmpty()
    {
        var store = new SettingsStore(_exeDir, _appData);
        File.WriteAllText(store.PortablePath,
            """{ "TestWriteNotHonoredDrives": null, "TestWriteConfirmedDrives": null, "ReadOffsets": null }""");

        var s = store.Load();

        s.TestWriteNotHonoredDrives.Should().NotBeNull().And.BeEmpty();
        s.TestWriteConfirmedDrives.Should().NotBeNull().And.BeEmpty();
        s.ReadOffsets.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void Settings_clamp_player_seconds()
    {
        var store = new SettingsStore(_exeDir, _appData);
        new AppSettings(CultureInfo.InvariantCulture).IntroScanSeconds.Should().Be(10);
        new AppSettings(CultureInfo.InvariantCulture).AcrossChangeSeconds.Should().Be(5);
        File.WriteAllText(store.PortablePath, """{ "IntroScanSeconds": 99, "AcrossChangeSeconds": 0 }""");

        var s = store.Load();

        s.IntroScanSeconds.Should().Be(30);
        s.AcrossChangeSeconds.Should().Be(2);
    }

    [Fact]
    public void Save_NothingWritable_ReturnsFalse_DoesNotThrow()
    {
        var blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "file, not a folder");
        var store = new SettingsStore(Path.Combine(_root, "missing-exe-dir"), Path.Combine(blocker, "MusicBurner"));
        var settings = store.Load();

        var ok = store.Save(settings);

        ok.Should().BeFalse();
        store.LastSaveError.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Save_LeavesNoTempFile()
    {
        var store = new SettingsStore(_exeDir, _appData);
        store.Save(store.Load()).Should().BeTrue();
        store.Save(store.Load()).Should().BeTrue();

        Directory.GetFiles(_exeDir).Select(Path.GetFileName).Should().Equal(SettingsStore.FileName);
    }

    [Fact]
    public void Rip_settings_roundtrip()
    {
        var defaults = new AppSettings(CultureInfo.InvariantCulture);
        defaults.RipFolder.Should().BeNull();
        defaults.RipFormat.Should().Be(RipFormat.Flac);
        defaults.FlacLevel.Should().Be(4);
        defaults.Mp3Mode.Should().Be(Mp3Mode.Cbr);
        defaults.Mp3VbrQuality.Should().Be(0);
        defaults.Mp3CbrKbps.Should().Be(192);
        defaults.ReadOffsets.Should().BeEmpty();
        defaults.MusicBrainzLookup.Should().BeTrue();
        defaults.Encode.Should().Be(new EncodeSettings(RipFormat.Flac, 4, Mp3Mode.Cbr, 0, 192));
        defaults.ReadOffsetFor("HL-DT-ST|DVDRAM GU90N").Should().Be(0);

        var store = new SettingsStore(_exeDir, _appData);
        var s = store.Load();
        s.RipFolder = @"D:\Rips";
        s.RipFormat = RipFormat.Mp3;
        s.FlacLevel = 5;
        s.Mp3Mode = Mp3Mode.Cbr;
        s.Mp3VbrQuality = 4;
        s.Mp3CbrKbps = 192;
        s.ReadOffsets["HL-DT-ST|DVDRAM GU90N"] = 6;
        s.MusicBrainzLookup = false;
        store.Save(s).Should().BeTrue();

        var loaded = new SettingsStore(_exeDir, _appData).Load();
        loaded.RipFolder.Should().Be(@"D:\Rips");
        loaded.RipFormat.Should().Be(RipFormat.Mp3);
        loaded.FlacLevel.Should().Be(5);
        loaded.Mp3Mode.Should().Be(Mp3Mode.Cbr);
        loaded.Mp3VbrQuality.Should().Be(4);
        loaded.Mp3CbrKbps.Should().Be(192);
        loaded.ReadOffsets.Should().Equal(new Dictionary<string, int> { ["HL-DT-ST|DVDRAM GU90N"] = 6 });
        loaded.ReadOffsetFor("HL-DT-ST|DVDRAM GU90N").Should().Be(6);
        loaded.MusicBrainzLookup.Should().BeFalse();
        loaded.Encode.Should().Be(new EncodeSettings(RipFormat.Mp3, 5, Mp3Mode.Cbr, 4, 192));

        // A settings file written before the rip feature: every rip value takes its default.
        File.WriteAllText(store.PortablePath, """{ "Theme": "Light", "Copies": 2 }""");
        var old = new SettingsStore(_exeDir, _appData).Load();
        old.Copies.Should().Be(2);
        old.RipFolder.Should().BeNull();
        old.RipFormat.Should().Be(RipFormat.Flac);
        old.FlacLevel.Should().Be(4);
        old.Mp3Mode.Should().Be(Mp3Mode.Cbr);
        old.Mp3VbrQuality.Should().Be(0);
        old.Mp3CbrKbps.Should().Be(192);
        old.ReadOffsets.Should().BeEmpty();
        old.MusicBrainzLookup.Should().BeTrue();
    }

    [Fact]
    public void Rip_settings_out_of_range_are_sanitized()
    {
        var store = new SettingsStore(_exeDir, _appData);
        File.WriteAllText(store.PortablePath,
            """{ "RipFolder": "  ", "RipFormat": 9, "FlacLevel": 12, "Mp3Mode": 5, "Mp3VbrQuality": -1, "Mp3CbrKbps": 200, "ReadOffsets": { "A|B": 5000, "C|D": -4000, "": 3 } }""");

        var s = store.Load();

        s.RipFolder.Should().BeNull();
        s.RipFormat.Should().Be(RipFormat.Flac);
        s.FlacLevel.Should().Be(8);
        s.Mp3Mode.Should().Be(Mp3Mode.Cbr);
        s.Mp3VbrQuality.Should().Be(0);
        s.Mp3CbrKbps.Should().Be(192);
        s.ReadOffsets.Should().Equal(new Dictionary<string, int> { ["A|B"] = 3000, ["C|D"] = -3000 });
        s.Encode.Validated().Should().NotBeNull();
    }
}
