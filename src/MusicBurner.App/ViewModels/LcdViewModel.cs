using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.ViewModels;

/// <summary>What the LCD is showing (spec §6.2).</summary>
public enum LcdState
{
    NoDisc,
    Ready,
    EraseRw,
    Unusable,
    Over,
    CdTextOver,
    Rec,
    Verify,
    VerifyOk,
    VerifyErr,
    InsertDisc,
    CloseTray,
    ReloadDisc,
    Preparing,
    Erasing,

    /// <summary>A closed CD with an audio TOC (finalized CD-R, or CD-ROM profile): <c>CLOSED DISC · 31:33</c>.</summary>
    ClosedDisc,
}

/// <summary>
/// LCD panel model (spec §6.2): status line, big <c>used / capacity</c> time, album line or alert,
/// minute ruler capacity, fill bar and bottom summary. Times are whole <c>m:ss</c> (75 sectors per second).
/// </summary>
public sealed partial class LcdViewModel : ObservableObject
{
    /// <summary>Sectors per second of audio.</summary>
    public const int SectorsPerSecond = 75;

    /// <summary>Capacity assumed without a disc: 80:00.</summary>
    public const long AssumedCapacitySectors = 80 * 60 * SectorsPerSecond;

    private readonly Localizer _loc;
    private UpdateArgs _last = new(null, 0, 0, 0, 0, TimeSpan.Zero);
    private Func<string>? _operationText;

    /// <summary>Creates the model; the speed shown starts at the settings default.</summary>
    public LcdViewModel(AppSettings settings, Localizer? localizer = null)
    {
        _loc = localizer ?? Localizer.Instance;
        _loc.LanguageChanged += (_, _) =>
        {
            Refresh();
            OnPropertyChanged(nameof(StatusLine));
            OnPropertyChanged(nameof(CopiesText));
        };
        SpeedX = settings.SpeedX;
        _copies = Math.Clamp(settings.Copies, MinCopies, MaxCopies);
        Refresh();
    }

    /// <summary>Fewest copies the LCD copies field accepts.</summary>
    public const int MinCopies = 1;

    /// <summary>Most copies the LCD copies field accepts.</summary>
    public const int MaxCopies = 99;

    private int _copies;

    /// <summary>
    /// Copies to burn, edited on the LCD (<c>COPIES 01</c> with ▲▼); clamped to <see cref="MinCopies"/>..<see cref="MaxCopies"/>.
    /// The window writes it to the persisted settings (shared with the Options window).
    /// </summary>
    public int Copies
    {
        get => _copies;
        set
        {
            if (SetProperty(ref _copies, Math.Clamp(value, MinCopies, MaxCopies))) OnPropertyChanged(nameof(CopiesText));
        }
    }

    /// <summary>
    /// A disc operation (burn, erase, verification) is running: the CD icon spins and the copies field is locked.
    /// Set by the window for the whole run.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditCopies), nameof(CopiesText), nameof(IsDiscSpinning))]
    private bool isOperationActive;

    /// <summary>Copy being written during a run (1-based); 0 before the first one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopiesText))]
    private int currentCopy;

    /// <summary>Copies of the current run; 0 before the run reports them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopiesText))]
    private int totalCopies;

    /// <summary>
    /// The CD icon turns: an operation runs and the drive is working. It stands still while the run waits for the user
    /// (insert the next disc, close the tray, reload for the simulation check) and on a verification result (e.g. while
    /// asking whether to go on after <c>VERIFY ERR</c>).
    /// </summary>
    public bool IsDiscSpinning =>
        IsOperationActive && State is not (LcdState.InsertDisc or LcdState.CloseTray or LcdState.ReloadDisc
                                           or LcdState.VerifyOk or LcdState.VerifyErr);

    /// <summary>The copies field can be changed (not during a disc operation).</summary>
    public bool CanEditCopies => !IsOperationActive;

    /// <summary>
    /// Copies field: <c>COPIES 01</c> when idle; <c>COPY 1/3</c> while a run of several copies writes one of them.
    /// </summary>
    public string CopiesText =>
        IsOperationActive && TotalCopies > 1 && CurrentCopy > 0
            ? _loc.Format("LcdCopyProgress", CurrentCopy, TotalCopies)
            : _loc.Format("LcdCopies", Copies.ToString("00", CultureInfo.InvariantCulture));

    /// <summary>Adds one copy (up to <see cref="MaxCopies"/>); nothing during an operation.</summary>
    public void IncrementCopies()
    {
        if (CanEditCopies) Copies++;
    }

    /// <summary>Removes one copy (down to <see cref="MinCopies"/>); nothing during an operation.</summary>
    public void DecrementCopies()
    {
        if (CanEditCopies) Copies--;
    }

    /// <summary>Shows which copy of the run is being written (<c>COPY n/N</c>).</summary>
    public void ShowCopy(int n, int total)
    {
        TotalCopies = Math.Max(0, total);
        CurrentCopy = Math.Max(0, n);
    }

    partial void OnIsOperationActiveChanged(bool value)
    {
        // A new run starts counting again; the last run's copy is forgotten when it ends.
        CurrentCopy = 0;
        TotalCopies = 0;
    }

    /// <summary>Drive name shown first in the status line, e.g. <c>F: GU90N</c>; null = no drive.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine))]
    private string? driveName;

    /// <summary>Selected write speed (×).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine))]
    private int speedX;

    /// <summary>Album title.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlbumLine))]
    private string? album;

    /// <summary>Album artist.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlbumLine))]
    private string? artist;

    /// <summary>Current state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOver), nameof(IsInactive), nameof(HasAlert), nameof(IsVerifying), nameof(IsDiscSpinning))]
    private LcdState state;

    /// <summary>
    /// REC may be enabled: a usable blank disc, or a used CD-RW of known capacity (REC then asks to erase it), with
    /// everything fitting (time and CD-Text). False during an operation.
    /// </summary>
    [ObservableProperty]
    private bool canRecord;

    /// <summary>Big time, e.g. <c>57:10 / 79:57</c>.</summary>
    [ObservableProperty]
    private string timeText = "";

    /// <summary>Used part of <see cref="TimeText"/> (seven-segment digits).</summary>
    [ObservableProperty]
    private string usedText = "";

    /// <summary>Capacity part of <see cref="TimeText"/> (seven-segment digits).</summary>
    [ObservableProperty]
    private string capacityText = "";

    /// <summary>State message (e.g. <c>OVER +2:14</c>); empty when ready.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlert))]
    private string stateText = "";

    /// <summary>Alert line shown instead of the album line: <see cref="StateText"/> plus a hint.</summary>
    [ObservableProperty]
    private string alertLine = "";

    /// <summary>Bar fill in [0, 1].</summary>
    [ObservableProperty]
    private double fillFraction;

    /// <summary>
    /// The ruler reads 0..100 % instead of minutes: an operation (preparing, REC, verify, ...) is shown and
    /// <see cref="FillFraction"/> is the progress of its current phase. Back to minutes at <see cref="EndOperation"/>.
    /// </summary>
    [ObservableProperty]
    private bool isPercentScale;

    /// <summary>Capacity in minutes for the ruler.</summary>
    [ObservableProperty]
    private double capacityMinutes = AssumedCapacitySectors / (60.0 * SectorsPerSecond);

    /// <summary>Summary line: CD-Text %, tracks, initial pause, free time, estimate.</summary>
    [ObservableProperty]
    private string bottomLine = "";

    /// <summary>
    /// Burn mode with a project and an audio CD in the drive: the summary line gives way to "Audio CD · press Play"
    /// (design §5.3). Set by the window.
    /// </summary>
    [ObservableProperty]
    private bool audioCdHint;

    /// <summary>
    /// Play mode model shown by the Play face (design §5.1); null when no player is wired. Set by the window. Kept here,
    /// not read through the window's DataContext, so the LCD bindings never see a DataContext that is not set yet.
    /// </summary>
    [ObservableProperty]
    private PlayerViewModel? playFace;

    /// <summary>The LCD shows the Play face instead of the Burn face (Play mode). Set by the window.</summary>
    [ObservableProperty]
    private bool isPlayFace;

    /// <summary>
    /// Rip mode model shown by the Rip face (CD rip design §5.1); null when no rip is wired. Set by the window, for the
    /// same reason as <see cref="PlayFace"/>.
    /// </summary>
    [ObservableProperty]
    private RipViewModel? ripFace;

    /// <summary>The LCD shows the Rip face instead of the Burn face (Rip mode). Set by the window.</summary>
    [ObservableProperty]
    private bool isRipFace;

    /// <summary>Medium label used in the status line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine))]
    private string mediumText = "";

    /// <summary>CD-Text on/off label used in the status line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine))]
    private string cdTextText = "";

    /// <summary>Status line: drive · medium · CD-Text · speed.</summary>
    public string StatusLine
    {
        get
        {
            if (DriveName is null) return _loc["LcdNoDrive"];
            return MediumText.Length == 0 ? DriveName : $"{DriveName} · {MediumText} · {CdTextText} · {SpeedX}x";
        }
    }

    /// <summary>Album and artist, upper-case, e.g. <c>NOCHES DE RUTA — LOS FAROS</c>.</summary>
    public string AlbumLine =>
        string.Join(" — ", new[] { Album, Artist }.Where(s => !string.IsNullOrWhiteSpace(s)))
              .ToUpper(CultureInfo.InvariantCulture);

    /// <summary>Over capacity: the bar blinks and the end line shows.</summary>
    public bool IsOver => State == LcdState.Over;

    /// <summary>Grey meter (no disc).</summary>
    public bool IsInactive => State == LcdState.NoDisc;

    /// <summary>
    /// The disc is already written: verifying it (or reloading it for the verification). Stopping now only skips
    /// the check.
    /// </summary>
    public bool IsVerifying => State is LcdState.Verify or LcdState.VerifyOk or LcdState.VerifyErr or LcdState.CloseTray;

    /// <summary>An alert replaces the album line.</summary>
    public bool HasAlert => StateText.Length > 0;

    /// <summary>Recomputes the LCD from the medium and project figures.</summary>
    public void Update(MediaInfo? media, long usedSectors, double cdTextPercent, int tracks, int initialSilenceS,
                       TimeSpan estimate)
    {
        // An operation in progress (REC, VERIFY, ...) keeps its text until EndOperation.
        _last = new UpdateArgs(media, Math.Max(0, usedSectors), cdTextPercent, tracks, initialSilenceS, estimate);
        Refresh();
    }

    /// <summary>Shows <c>REC nn% · 16x</c> during a burn.</summary>
    public void ShowRec(double fraction, int speed) =>
        ShowOperation(LcdState.Rec, () => _loc.Format("LcdRec", Percent(fraction), speed), fraction);

    /// <summary>Shows <c>VERIFY nn%</c>.</summary>
    public void ShowVerify(double fraction) =>
        ShowOperation(LcdState.Verify, () => _loc.Format("LcdVerify", Percent(fraction)), fraction);

    /// <summary>
    /// Shows <c>VERIFY OK</c> or <c>VERIFY ERR n</c>; a clean result whose CD-Text could not be read back shows
    /// <c>VERIFY OK · CD-TEXT N/V</c> (not verifiable is not an error, spec §9.5). A clean quick verification
    /// (<paramref name="sampled"/>) says so: <c>VERIFY OK (QUICK)</c>.
    /// </summary>
    public void ShowVerifyResult(int errors, bool cdTextNotVerifiable = false, bool sampled = false) =>
        ShowOperation(errors == 0 ? LcdState.VerifyOk : LcdState.VerifyErr,
                      () => errors != 0 ? _loc.Format("LcdVerifyErr", errors)
                          : _loc["LcdVerifyOk" + (sampled ? "Quick" : "") + (cdTextNotVerifiable ? "CdTextNv" : "")], 1);

    /// <summary>Shows <c>PREPARING nn%</c> while the temporary disc image is built.</summary>
    public void ShowPreparing(double fraction) =>
        ShowOperation(LcdState.Preparing, () => _loc.Format("LcdPreparing", Percent(fraction)), fraction);

    /// <summary>Shows <c>ERASING</c> while a CD-RW is quick-erased.</summary>
    public void ShowErasing() => ShowOperation(LcdState.Erasing, () => _loc["LcdErasing"], 0);

    /// <summary>An operation text (REC, VERIFY, ...) is shown until <see cref="EndOperation"/>.</summary>
    public bool InOperation => _operationText is not null;

    /// <summary>Shows <c>INSERT DISC n/N</c> between copies.</summary>
    public void ShowInsertDisc(int n, int total) =>
        ShowOperation(LcdState.InsertDisc, () => _loc.Format("LcdInsertDisc", n, total), FillFraction);

    /// <summary>Shows <c>CLOSE THE TRAY</c>.</summary>
    public void ShowCloseTray() => ShowOperation(LcdState.CloseTray, () => _loc["LcdCloseTray"], FillFraction);

    /// <summary>
    /// Shows <c>REMOVE AND REINSERT THE DISC TO CHECK THE SIMULATION</c>: after a simulation the drive's view of the
    /// disc is only trustworthy once the disc has been reloaded.
    /// </summary>
    public void ShowReloadForSimulationCheck() =>
        ShowOperation(LcdState.ReloadDisc, () => _loc["LcdReloadSimulation"], FillFraction);

    /// <summary>Leaves an operation state and returns to the medium/project view.</summary>
    public void EndOperation()
    {
        _operationText = null;
        IsPercentScale = false;
        Refresh();
    }

    private void ShowOperation(LcdState s, Func<string> text, double fraction)
    {
        _operationText = text;
        IsPercentScale = true;
        State = s;
        CanRecord = false;
        StateText = text();
        AlertLine = StateText;
        FillFraction = Math.Clamp(fraction, 0, 1);
    }

    private void Refresh()
    {
        var (media, used, cdText, tracks, silence, estimate) = _last;
        var hasDisc = media is not null && media.Kind != MediaKind.None;
        var capacity = hasDisc ? Math.Max(0, media!.LastLeadOutLba) : AssumedCapacitySectors;
        if (capacity == 0) capacity = AssumedCapacitySectors;

        CapacityMinutes = capacity / (60.0 * SectorsPerSecond);
        UsedText = Mmss(used);
        CapacityText = Mmss(capacity);
        TimeText = $"{UsedText} / {CapacityText}";
        MediumText = !hasDisc ? "" : MediumName(media!, capacity);
        CdTextText = _loc[media?.CdTextCapable == true ? "LcdCdTextOn" : "LcdCdTextOff"];

        var free = Math.Max(0, capacity - used);
        var trackText = tracks == 1 ? _loc["LcdTracksOne"] : _loc.Format("LcdTracksMany", tracks);
        var bottom = _loc.Format("LcdBottom", (int)Math.Round(cdText), trackText, silence, Mmss(free));
        if (estimate > TimeSpan.Zero)
            bottom += " · " + _loc.Format("LcdEstimate", Mmss((long)(estimate.TotalSeconds * SectorsPerSecond)));
        BottomLine = bottom;

        if (_operationText is not null)
        {
            StateText = AlertLine = _operationText();
            return;
        }

        var over = used > capacity;
        var erasable = hasDisc && IsErasableRw(media);
        var s = !hasDisc ? LcdState.NoDisc
            : !erasable && media!.ClosedAudio ? LcdState.ClosedDisc
            : !erasable && !IsUsableBlank(media) ? LcdState.Unusable
            : over ? LcdState.Over
            : cdText > 100 ? LcdState.CdTextOver
            : erasable ? LcdState.EraseRw
            : LcdState.Ready;

        FillFraction = capacity == 0 ? 0 : Math.Min(1, (double)used / capacity);
        State = s;
        // A used CD-RW can be erased and burned by REC, but only when its capacity is known: the burn checks that the
        // project fits before erasing anything.
        CanRecord = s == LcdState.Ready || (s == LcdState.EraseRw && media!.LastLeadOutLba > 0);
        switch (s)
        {
            case LcdState.ClosedDisc:
                StateText = AlertLine = _loc.Format("LcdClosedDisc", Mmss(media!.TocLeadOutLba));
                break;
            case LcdState.Over:
                StateText = _loc.Format("LcdOver", "+" + Mmss(used - capacity, roundUp: true));
                AlertLine = $"{StateText} — {_loc["LcdOverHint"]}";
                break;
            case LcdState.CdTextOver:
                StateText = _loc["LcdCdTextOver"];
                AlertLine = $"{StateText} — {_loc["LcdCdTextOverHint"]}";
                break;
            case LcdState.NoDisc:
                StateText = AlertLine = _loc["LcdNoDisc"];
                break;
            case LcdState.EraseRw:
                StateText = AlertLine = _loc["LcdEraseRw"];
                break;
            case LcdState.Unusable:
                StateText = AlertLine = _loc["LcdUnusable"];
                break;
            default:
                StateText = AlertLine = "";
                break;
        }
    }

    /// <summary>True for a blank CD-R or CD-RW (the only media REC accepts).</summary>
    public static bool IsUsableBlank(MediaInfo? m) =>
        m is { Kind: MediaKind.CdR or MediaKind.CdRw, State: MediaState.Blank };

    /// <summary>True for a CD-RW with data (appendable or closed): REC erases it first.</summary>
    public static bool IsErasableRw(MediaInfo? m) =>
        m is { Kind: MediaKind.CdRw, State: MediaState.Appendable or MediaState.Closed };

    private string MediumName(MediaInfo m, long capacity)
    {
        var mini = DiscScale.IsMiniCd(capacity / (60.0 * SectorsPerSecond));
        return m.Kind switch
        {
            MediaKind.CdR => mini ? "MINI CD-R" : "CD-R",
            MediaKind.CdRw => mini ? "MINI CD-RW" : "CD-RW",
            MediaKind.CdRom => "CD",
            _ => _loc["LcdMediumOther"],
        };
    }

    private static int Percent(double fraction) => (int)Math.Floor(Math.Clamp(fraction, 0, 1) * 100);

    /// <summary>Formats sectors as <c>m:ss</c>, truncating (or rounding up) partial seconds.</summary>
    public static string Mmss(long sectors, bool roundUp = false)
    {
        var seconds = roundUp ? (sectors + SectorsPerSecond - 1) / SectorsPerSecond : sectors / SectorsPerSecond;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    private sealed record UpdateArgs(MediaInfo? Media, long Used, double CdText, int Tracks, int Silence, TimeSpan Estimate);
}
