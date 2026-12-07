using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using MusicBurner.Optical;

namespace MusicBurner.App.ViewModels;

/// <summary>A color swatch of the Options palette.</summary>
public sealed partial class ColorSwatch(string hex) : ObservableObject
{
    /// <summary>Color as <c>#RRGGBB</c>.</summary>
    public string Hex { get; } = hex;

    /// <summary>Currently selected.</summary>
    [ObservableProperty]
    private bool isSelected;
}

/// <summary>
/// Options window (spec §6.6): appearance (theme, LCD/accent colors, reset, UI language), burn defaults,
/// CD-Text, metadata defaults, player scan durations, rip settings (CD rip design §5.4) and, with several recorders, the
/// drive selector (§9.1). Every change is
/// written to <see cref="AppSettings"/> and saved to the portable file immediately.
/// </summary>
public sealed partial class OptionsViewModel : ObservableObject, IDisposable
{
    /// <summary>LCD color palette (hifi-themes-v2.html).</summary>
    public static readonly IReadOnlyList<string> LcdPalette = ["#FF3B2F", "#FFB000", "#4DFF88", "#4CC3FF", "#E8E8E8"];

    /// <summary>Accent color palette (hifi-themes-v2.html).</summary>
    public static readonly IReadOnlyList<string> AccentPalette = ["#D4281C", "#E0761B", "#2F8F5A", "#2A6FD1", "#7A4CC9"];

    /// <summary>Common CD-Text languages (EBU Tech 3264 codes).</summary>
    public static readonly IReadOnlyList<(byte Code, string Key)> CdTextLanguages =
    [
        (0x0A, "CdTextLangSpanish"), (0x09, "CdTextLangEnglish"), (0x21, "CdTextLangPortuguese"),
        (0x0F, "CdTextLangFrench"), (0x08, "CdTextLangGerman"), (0x15, "CdTextLangItalian"),
        (0x03, "CdTextLangCatalan"), (0x1D, "CdTextLangDutch"), (0x69, "CdTextLangJapanese"),
        (0x00, "CdTextLangUnknown"),
    ];

    /// <summary>Default speeds offered when no disc dictates the list.</summary>
    public static readonly IReadOnlyList<int> StandardSpeeds = [4, 8, 10, 12, 16, 20, 24, 32, 40, 48];

    private readonly AppSettings _s;
    private readonly SettingsStore _store;
    private readonly Services.DriveFlags? _flags;
    private readonly List<IDisposable> _choices = [];
    private readonly SynchronizationContext? _sync;
    private bool _loading = true;
    private bool _loadingOffset;
    private bool _disposed;

    /// <summary>Read offset key (<c>vendor|product</c>) of the drive shown; null while its identity is unknown.</summary>
    private string? _offsetKey;

    /// <summary>Creates the model over the shared settings instance.</summary>
    /// <param name="flags">Session drive flags: simulation is hidden for drives that ignored it (persisted per drive identity).</param>
    /// <param name="ripLogs">Where rip logs go (shown with an "Open folder" button); the program folder rule by default.</param>
    public OptionsViewModel(AppSettings settings, SettingsStore store, IDriveWatcher drives, Services.DriveFlags? flags = null,
                            RipLogFolder? ripLogs = null)
    {
        _flags = flags;
        _s = settings;
        _store = store;
        _sync = SynchronizationContext.Current;

        LcdSwatches = LcdPalette.Select(h => new ColorSwatch(h)).ToList();
        AccentSwatches = AccentPalette.Select(h => new ColorSwatch(h)).ToList();
        Languages = Track(Localizer.SupportedLanguages.Select(c => Choice<string>.Keyed(c, "LanguageName_" + c)));
        ReplayGainModes = Track(Enum.GetValues<ReplayGainMode>().Select(m => Choice<ReplayGainMode>.Keyed(m, "ReplayGain" + m)));
        VerifyModes = Track(Enum.GetValues<VerifyMode>().Select(m => Choice<VerifyMode>.Keyed(m, "VerifyMode" + m)));
        CdTextLanguageChoices = Track(CdTextLanguages.Select(l => Choice<byte>.Keyed(l.Code, l.Key)));
        SpeedChoices = StandardSpeeds.Append(settings.SpeedX).Distinct().Order().ToList();
        Drives = drives.Drives;

        IsLightTheme = settings.Theme == AppTheme.Light;
        LcdColor = settings.LcdColor;
        AccentColor = settings.AccentColor;
        SelectedLanguage = Languages.FirstOrDefault(c => c.Value == settings.UiLanguage) ?? Languages[0];
        SpeedX = settings.SpeedX;
        PauseSeconds = settings.PauseSectors / LcdViewModel.SectorsPerSecond;
        InitialSilenceSeconds = settings.InitialSilenceSectors / LcdViewModel.SectorsPerSecond;
        SelectedReplayGain = ReplayGainModes.First(c => c.Value == settings.ReplayGain);
        TestWrite = settings.TestWrite;
        Copies = settings.Copies;
        Verify = settings.Verify;
        SelectedVerifyMode = VerifyModes.FirstOrDefault(c => c.Value == settings.VerifyMode) ?? VerifyModes[0];
        SelectedCdTextLanguage = CdTextLanguageChoices.FirstOrDefault(c => c.Value == settings.CdTextLanguage)
                                 ?? AddCdTextLanguage(settings.CdTextLanguage);
        AsciiOnly = settings.AsciiOnly;
        ExtraDefault = settings.ExtraDefault;
        IntroScanSeconds = settings.IntroScanSeconds;
        AcrossChangeSeconds = settings.AcrossChangeSeconds;
        SelectedDrive = Drives.FirstOrDefault(d => d.Id == settings.DriveId) ?? Drives.FirstOrDefault();
        foreach (var w in LcdSwatches) w.IsSelected = w.Hex == settings.LcdColor;
        foreach (var w in AccentSwatches) w.IsSelected = w.Hex == settings.AccentColor;

        RipFormats = Track(Enum.GetValues<RipFormat>().Select(f => Choice<RipFormat>.Keyed(f, "RipFormat" + f)));
        Mp3Modes = Track(Enum.GetValues<Mp3Mode>().Select(m => Choice<Mp3Mode>.Keyed(m, "Mp3Mode" + m)));
        RipFolder = settings.RipFolder ?? DefaultRipFolder;
        SelectedRipFormat = RipFormats.FirstOrDefault(c => c.Value == settings.RipFormat) ?? RipFormats[0];
        FlacLevel = settings.FlacLevel;
        SelectedMp3Mode = Mp3Modes.FirstOrDefault(c => c.Value == settings.Mp3Mode) ?? Mp3Modes[0];
        Mp3VbrQuality = settings.Mp3VbrQuality;
        Mp3CbrKbps = settings.Mp3CbrKbps;
        MusicBrainzLookup = settings.MusicBrainzLookup;
        RipLogFolderPath = (ripLogs ?? new RipLogFolder()).Resolve();
        LoadReadOffset();
        if (_flags is not null) _flags.Changed += OnFlagsChanged;
        _loading = false;
    }

    /// <summary>Theme, colors or language changed: re-apply them to the running app.</summary>
    public event EventHandler? AppearanceChanged;

    /// <summary>A setting that affects the main window changed (drive, burn defaults, Extra default).</summary>
    public event EventHandler? SettingsChanged;

    // --- Appearance ---

    /// <summary>Light theme selected (dark otherwise).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme))]
    private bool isLightTheme;

    /// <summary>Dark theme selected.</summary>
    public bool IsDarkTheme
    {
        get => !IsLightTheme;
        set => IsLightTheme = !value;
    }

    /// <summary>LCD color swatches.</summary>
    public IReadOnlyList<ColorSwatch> LcdSwatches { get; }

    /// <summary>Accent color swatches.</summary>
    public IReadOnlyList<ColorSwatch> AccentSwatches { get; }

    /// <summary>LCD color (<c>#RRGGBB</c>); invalid input is ignored.</summary>
    [ObservableProperty]
    private string lcdColor = AppSettings.DefaultLcdColor;

    /// <summary>Accent color (<c>#RRGGBB</c>); invalid input is ignored.</summary>
    [ObservableProperty]
    private string accentColor = AppSettings.DefaultAccentColor;

    /// <summary>UI languages.</summary>
    public IReadOnlyList<Choice<string>> Languages { get; }

    /// <summary>Selected UI language.</summary>
    [ObservableProperty]
    private Choice<string>? selectedLanguage;

    // --- Burn defaults ---

    /// <summary>Speeds offered as default.</summary>
    public IReadOnlyList<int> SpeedChoices { get; }

    /// <summary>Default write speed.</summary>
    [ObservableProperty]
    private int speedX;

    /// <summary>Seconds offered for pauses and initial silence (spec §9.2: 0–10 s).</summary>
    public IReadOnlyList<int> SecondsChoices { get; } = Enumerable.Range(0, 11).ToList();

    /// <summary>Pause between tracks, seconds.</summary>
    [ObservableProperty]
    private int pauseSeconds;

    /// <summary>Initial silence, seconds.</summary>
    [ObservableProperty]
    private int initialSilenceSeconds;

    /// <summary>ReplayGain modes.</summary>
    public IReadOnlyList<Choice<ReplayGainMode>> ReplayGainModes { get; }

    /// <summary>Selected ReplayGain mode.</summary>
    [ObservableProperty]
    private Choice<ReplayGainMode>? selectedReplayGain;

    /// <summary>Simulation (Test Write).</summary>
    [ObservableProperty]
    private bool testWrite;

    /// <summary>Copies offered.</summary>
    public IReadOnlyList<int> CopiesChoices { get; } = Enumerable.Range(1, 99).ToList();

    /// <summary>Number of copies.</summary>
    [ObservableProperty]
    private int copies;

    /// <summary>Verify after burning.</summary>
    [ObservableProperty]
    private bool verify;

    /// <summary>Verification modes: full or quick (sampling).</summary>
    public IReadOnlyList<Choice<VerifyMode>> VerifyModes { get; }

    /// <summary>Selected verification mode (only meaningful while <see cref="Verify"/> is on).</summary>
    [ObservableProperty]
    private Choice<VerifyMode>? selectedVerifyMode;

    // --- CD-Text ---

    /// <summary>CD-Text block languages.</summary>
    public IReadOnlyList<Choice<byte>> CdTextLanguageChoices { get; private set; }

    /// <summary>Selected CD-Text language.</summary>
    [ObservableProperty]
    private Choice<byte>? selectedCdTextLanguage;

    /// <summary>Restrict CD-Text to ASCII (otherwise ISO-8859-1).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLatin1))]
    private bool asciiOnly;

    /// <summary>ISO-8859-1 character set selected.</summary>
    public bool IsLatin1
    {
        get => !AsciiOnly;
        set => AsciiOnly = !value;
    }

    // --- Metadata ---

    /// <summary>Extra columns visible by default.</summary>
    [ObservableProperty]
    private bool extraDefault;

    // --- Player ---

    /// <summary>Seconds offered for Intro scan (design §5.4: 3–30 s).</summary>
    public IReadOnlyList<int> IntroScanChoices { get; } =
        Enumerable.Range(AppSettings.MinIntroScanSeconds,
                         AppSettings.MaxIntroScanSeconds - AppSettings.MinIntroScanSeconds + 1).ToList();

    /// <summary>Seconds offered for Across changes, per side (design §5.4: 2–15 s).</summary>
    public IReadOnlyList<int> AcrossChangeChoices { get; } =
        Enumerable.Range(AppSettings.MinAcrossChangeSeconds,
                         AppSettings.MaxAcrossChangeSeconds - AppSettings.MinAcrossChangeSeconds + 1).ToList();

    /// <summary>Seconds of each track in Intro scan.</summary>
    [ObservableProperty]
    private int introScanSeconds;

    /// <summary>Seconds on each side of a track change in Across changes.</summary>
    [ObservableProperty]
    private int acrossChangeSeconds;

    // --- Drive ---

    /// <summary>Present recorders.</summary>
    public IReadOnlyList<DriveId> Drives { get; }

    /// <summary>The recorder selector is shown only with more than one drive (spec §9.1).</summary>
    public bool ShowDriveSelector => Drives.Count > 1;

    /// <summary>Selected recorder; also the drive whose read offset is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestWriteAvailable))]
    private DriveId? selectedDrive;

    /// <summary>The simulation option is offered: hidden for a drive that ignored Test Write and burned for real (spec §9.3).</summary>
    public bool TestWriteAvailable => _flags?.TestWriteAvailable(SelectedDrive ?? Drives.FirstOrDefault()) ?? true;

    // --- Rip (CD rip design §5.4) ---

    /// <summary>Default base folder of rips: the user's Music folder.</summary>
    public static string DefaultRipFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    /// <summary>Base folder of rips (<c>Base\Artist\Album\</c>).</summary>
    [ObservableProperty]
    private string ripFolder = "";

    /// <summary>Output formats: FLAC or MP3.</summary>
    public IReadOnlyList<Choice<RipFormat>> RipFormats { get; }

    /// <summary>Selected output format.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFlac), nameof(IsMp3), nameof(IsMp3Vbr), nameof(IsMp3Cbr))]
    private Choice<RipFormat>? selectedRipFormat;

    /// <summary>FLAC selected: its compression level is shown.</summary>
    public bool IsFlac => SelectedRipFormat?.Value == RipFormat.Flac;

    /// <summary>MP3 selected: its mode and quality are shown.</summary>
    public bool IsMp3 => SelectedRipFormat?.Value == RipFormat.Mp3;

    /// <summary>FLAC compression levels 0–8 (all lossless).</summary>
    public IReadOnlyList<int> FlacLevelChoices { get; } = Enumerable.Range(0, 9).ToList();

    /// <summary>FLAC compression level.</summary>
    [ObservableProperty]
    private int flacLevel;

    /// <summary>MP3 rate control modes: VBR or CBR.</summary>
    public IReadOnlyList<Choice<Mp3Mode>> Mp3Modes { get; }

    /// <summary>Selected MP3 mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMp3Vbr), nameof(IsMp3Cbr))]
    private Choice<Mp3Mode>? selectedMp3Mode;

    /// <summary>MP3 in VBR mode: the V0–V9 quality is shown.</summary>
    public bool IsMp3Vbr => IsMp3 && SelectedMp3Mode?.Value == Mp3Mode.Vbr;

    /// <summary>MP3 in CBR mode: the bit rate is shown.</summary>
    public bool IsMp3Cbr => IsMp3 && SelectedMp3Mode?.Value == Mp3Mode.Cbr;

    /// <summary>LAME VBR qualities V0 (best) to V9.</summary>
    public IReadOnlyList<int> Mp3VbrQualityChoices { get; } = Enumerable.Range(0, 10).ToList();

    /// <summary>LAME VBR quality.</summary>
    [ObservableProperty]
    private int mp3VbrQuality;

    /// <summary>CBR bit rates in kbit/s.</summary>
    public IReadOnlyList<int> Mp3CbrChoices { get; } = EncodeSettings.CbrBitrates;

    /// <summary>CBR bit rate in kbit/s.</summary>
    [ObservableProperty]
    private int mp3CbrKbps;

    /// <summary>Lowest read offset accepted, in samples (decimal for <c>NumericUpDown</c>).</summary>
    public decimal MinReadOffset => AppSettings.MinReadOffset;

    /// <summary>Highest read offset accepted, in samples (decimal for <c>NumericUpDown</c>).</summary>
    public decimal MaxReadOffset => AppSettings.MaxReadOffset;

    /// <summary>Read offset of the selected drive's model, in samples (−3000..+3000).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadOffsetValue))]
    private int readOffset;

    /// <summary><see cref="ReadOffset"/> as the <c>decimal?</c> a <c>NumericUpDown</c> binds to; an empty box is ignored.</summary>
    public decimal? ReadOffsetValue
    {
        get => ReadOffset;
        set
        {
            if (value is { } v) ReadOffset = (int)Math.Clamp(Math.Round(v), AppSettings.MinReadOffset, AppSettings.MaxReadOffset);
            else OnPropertyChanged(); // restore the shown value
        }
    }

    /// <summary>The selected drive's identity is known: its offset can be edited.</summary>
    public bool ReadOffsetEnabled => _offsetKey is not null;

    /// <summary>A drive is present but its identity was not read yet: the offset is disabled with a notice.</summary>
    public bool ReadOffsetUnknownDrive => _offsetKey is null && OffsetDrive is not null;

    /// <summary>Look the disc up in MusicBrainz automatically.</summary>
    [ObservableProperty]
    private bool musicBrainzLookup;

    /// <summary>Folder of the rip logs (CD rip design §6.6).</summary>
    public string RipLogFolderPath { get; }

    // --- Storage notice ---

    /// <summary>Settings could not be stored next to the executable (spec §3).</summary>
    public bool UsingFallback => _store.UsingFallback;

    /// <summary>Last save failed (neither folder writable).</summary>
    public bool HasSaveError => _store.LastSaveError is not null;

    /// <summary>Error message of the last failed save.</summary>
    public string? SaveError => _store.LastSaveError;

    /// <summary>Where settings are being saved.</summary>
    public string SettingsPath => _store.CurrentPath;

    partial void OnIsLightThemeChanged(bool value)
    {
        if (_loading) return;
        _s.Theme = value ? AppTheme.Light : AppTheme.Dark;
        Commit(appearance: true);
    }

    partial void OnLcdColorChanged(string value)
    {
        if (_loading) return;
        var hex = ColorHex.Normalize(value);
        if (hex is not null)
        {
            _s.LcdColor = hex;
            Commit(appearance: true);
        }

        foreach (var w in LcdSwatches) w.IsSelected = w.Hex == _s.LcdColor;
    }

    partial void OnAccentColorChanged(string value)
    {
        if (_loading) return;
        var hex = ColorHex.Normalize(value);
        if (hex is not null)
        {
            _s.AccentColor = hex;
            Commit(appearance: true);
        }

        foreach (var w in AccentSwatches) w.IsSelected = w.Hex == _s.AccentColor;
    }

    partial void OnSelectedLanguageChanged(Choice<string>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.UiLanguage = value.Value;
        Commit(appearance: true);
    }

    partial void OnSpeedXChanged(int value)
    {
        if (_loading) return;
        if (value <= 0) return;
        _s.SpeedX = value;
        Commit();
    }

    partial void OnPauseSecondsChanged(int value)
    {
        if (_loading) return;
        _s.PauseSectors = Math.Clamp(value, 0, 10) * LcdViewModel.SectorsPerSecond;
        Commit();
    }

    partial void OnInitialSilenceSecondsChanged(int value)
    {
        if (_loading) return;
        _s.InitialSilenceSectors = Math.Clamp(value, 0, 10) * LcdViewModel.SectorsPerSecond;
        Commit();
    }

    partial void OnSelectedReplayGainChanged(Choice<ReplayGainMode>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.ReplayGain = value.Value;
        Commit();
    }

    partial void OnTestWriteChanged(bool value)
    {
        if (_loading) return;
        _s.TestWrite = value;
        Commit();
    }

    partial void OnCopiesChanged(int value)
    {
        if (_loading) return;
        if (value < 1) return;
        _s.Copies = value;
        Commit();
    }

    partial void OnVerifyChanged(bool value)
    {
        if (_loading) return;
        _s.Verify = value;
        Commit();
    }

    partial void OnSelectedVerifyModeChanged(Choice<VerifyMode>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.VerifyMode = value.Value;
        Commit();
    }

    partial void OnSelectedCdTextLanguageChanged(Choice<byte>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.CdTextLanguage = value.Value;
        Commit();
    }

    partial void OnAsciiOnlyChanged(bool value)
    {
        if (_loading) return;
        _s.AsciiOnly = value;
        Commit();
    }

    partial void OnExtraDefaultChanged(bool value)
    {
        if (_loading) return;
        _s.ExtraDefault = value;
        Commit();
    }

    partial void OnIntroScanSecondsChanged(int value)
    {
        if (_loading) return;
        _s.IntroScanSeconds = Math.Clamp(value, AppSettings.MinIntroScanSeconds, AppSettings.MaxIntroScanSeconds);
        Commit();
    }

    partial void OnAcrossChangeSecondsChanged(int value)
    {
        if (_loading) return;
        _s.AcrossChangeSeconds = Math.Clamp(value, AppSettings.MinAcrossChangeSeconds, AppSettings.MaxAcrossChangeSeconds);
        Commit();
    }

    partial void OnSelectedDriveChanged(DriveId? value)
    {
        if (_loading) return;
        if (value is null) return;
        LoadReadOffset();
        _s.DriveId = value.Id;
        Commit();
    }

    partial void OnRipFolderChanged(string value)
    {
        if (_loading) return;
        if (string.IsNullOrWhiteSpace(value)) return;
        _s.RipFolder = value.Trim();
        Commit();
    }

    partial void OnSelectedRipFormatChanged(Choice<RipFormat>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.RipFormat = value.Value;
        Commit();
    }

    partial void OnFlacLevelChanged(int value)
    {
        if (_loading) return;
        _s.FlacLevel = Math.Clamp(value, 0, 8);
        Commit();
    }

    partial void OnSelectedMp3ModeChanged(Choice<Mp3Mode>? value)
    {
        if (_loading) return;
        if (value is null) return;
        _s.Mp3Mode = value.Value;
        Commit();
    }

    partial void OnMp3VbrQualityChanged(int value)
    {
        if (_loading) return;
        _s.Mp3VbrQuality = Math.Clamp(value, 0, 9);
        Commit();
    }

    partial void OnMp3CbrKbpsChanged(int value)
    {
        if (_loading) return;
        if (!EncodeSettings.CbrBitrates.Contains(value)) return;
        _s.Mp3CbrKbps = value;
        Commit();
    }

    partial void OnReadOffsetChanged(int value)
    {
        if (_loading || _loadingOffset) return;
        var clamped = Math.Clamp(value, AppSettings.MinReadOffset, AppSettings.MaxReadOffset);
        if (clamped != value)
        {
            ReadOffset = clamped; // re-enters with the clamped value, which is then saved
            return;
        }

        if (_offsetKey is null) return; // unknown drive: nothing to save it under
        _s.ReadOffsets[_offsetKey] = value;
        Commit();
    }

    partial void OnMusicBrainzLookupChanged(bool value)
    {
        if (_loading) return;
        _s.MusicBrainzLookup = value;
        Commit();
    }

    /// <summary>The drive whose offset is shown: the selected one, or the only/first one.</summary>
    private DriveId? OffsetDrive => SelectedDrive ?? Drives.FirstOrDefault();

    /// <summary>Shows the saved offset of <see cref="OffsetDrive"/>'s model, or disables the field while its identity is unknown.</summary>
    private void LoadReadOffset()
    {
        var drive = OffsetDrive;
        _offsetKey = drive is not null && _flags is not null && _flags.Knows(drive)
            ? RipDriveKey.FromIdentity(_flags.IdentityOf(drive))
            : null;
        _loadingOffset = true;
        try
        {
            ReadOffset = _offsetKey is null ? 0 : _s.ReadOffsetFor(_offsetKey);
        }
        finally
        {
            _loadingOffset = false;
        }

        OnPropertyChanged(nameof(ReadOffsetEnabled));
        OnPropertyChanged(nameof(ReadOffsetUnknownDrive));
    }

    /// <summary>A drive identity was learned (possibly on a worker thread): refresh the offset field on the UI thread.</summary>
    private void OnFlagsChanged(object? sender, EventArgs e)
    {
        if (_sync is null || SynchronizationContext.Current == _sync) Refresh();
        else _sync.Post(_ => Refresh(), null);

        void Refresh()
        {
            if (_disposed) return;
            var key = OffsetDrive is { } d && _flags!.Knows(d) ? RipDriveKey.FromIdentity(_flags.IdentityOf(d)) : null;
            if (key != _offsetKey) LoadReadOffset();
        }
    }

    /// <summary>Picks a palette color for the LCD.</summary>
    [RelayCommand]
    private void PickLcdColor(string hex) => LcdColor = hex;

    /// <summary>Picks a palette color for the accent.</summary>
    [RelayCommand]
    private void PickAccentColor(string hex) => AccentColor = hex;

    /// <summary>Restores the default LCD and accent colors.</summary>
    [RelayCommand]
    private void ResetColors()
    {
        LcdColor = AppSettings.DefaultLcdColor;
        AccentColor = AppSettings.DefaultAccentColor;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        if (_flags is not null) _flags.Changed -= OnFlagsChanged;
        foreach (var c in _choices) c.Dispose();
        _choices.Clear();
    }

    private void Commit(bool appearance = false)
    {
        if (_loading) return;
        _store.Save(_s); // failures are surfaced through HasSaveError, never thrown at the UI
        OnPropertyChanged(nameof(HasSaveError));
        OnPropertyChanged(nameof(SaveError));
        OnPropertyChanged(nameof(UsingFallback));
        OnPropertyChanged(nameof(SettingsPath));
        if (appearance) AppearanceChanged?.Invoke(this, EventArgs.Empty);
        else SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private List<Choice<T>> Track<T>(IEnumerable<Choice<T>> choices)
    {
        var list = choices.ToList();
        _choices.AddRange(list);
        return list;
    }

    private Choice<byte> AddCdTextLanguage(byte code)
    {
        var custom = new Choice<byte>(code, _ => "0x" + code.ToString("X2", CultureInfo.InvariantCulture));
        _choices.Add(custom);
        CdTextLanguageChoices = [.. CdTextLanguageChoices, custom];
        return custom;
    }
}
