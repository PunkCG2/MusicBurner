using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Play;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// Play mode (design §5): LCD texts, the read-only track table and the transport over an <see cref="ICdPlayer"/>.
/// Player events arrive on worker threads and are applied on the UI context captured at construction (inline when
/// there is none, as in tests); an exception in a handler is logged and never reaches the player's threads.
/// While the player is playing or loading, or still has the CD-Text to read (it reads it while stopped or paused), a
/// <c>DriveMonitor.SuspendAsync</c> scope is held so the monitor's medium query (with MODE SELECT) never runs between
/// the player's drive commands; otherwise, paused, stopped or without a disc, the monitor polls again and detects a disc
/// change (design §6.3). The player itself is owned by the caller and not disposed here.
/// </summary>
public sealed partial class PlayerViewModel : ObservableObject, IDisposable
{
    /// <summary>How long an alert stays on the LCD.</summary>
    public static readonly TimeSpan AlertDuration = TimeSpan.FromSeconds(4);

    /// <summary>Back / forward step.</summary>
    public static readonly TimeSpan SkipStep = TimeSpan.FromSeconds(5);

    /// <summary>How often the position is read while in Play mode.</summary>
    public static readonly TimeSpan PositionPollInterval = TimeSpan.FromMilliseconds(250);

    private const int SectorsPerSecond = 75;
    private const string NoTime = "--:--";

    private readonly ICdPlayer _player;
    private readonly AppSettings _settings;
    private readonly Func<Task<IDisposable>> _suspendMonitor;
    private readonly Localizer _loc;
    private readonly Action<string> _diagnostics;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    private DiscToc? _rowsToc;
    private int _currentTrack;
    private bool _entered;
    private bool _disposed;
    private int _loadsInFlight;
    private bool _wantSuspended;
    private IDisposable? _monitorScope;
    private Task _monitorOp = Task.CompletedTask;
    private CancellationTokenSource? _loadCts;
    private ITimer? _pollTimer;
    private ITimer? _alertTimer;
    private int _alertGeneration;

    /// <summary>Creates the model over <paramref name="player"/>.</summary>
    /// <param name="player">The player engine (owned by the caller).</param>
    /// <param name="settings">Shared settings: Intro scan and Across changes durations.</param>
    /// <param name="suspendMonitor">Opens a <c>DriveMonitor.SuspendAsync</c> scope.</param>
    /// <param name="loc">Localizer (the app instance by default).</param>
    /// <param name="diagnostics">Diagnostic log sink (<c>--diag</c>); <see cref="Trace"/> warnings by default.</param>
    /// <param name="time">Clock for the alert timeout and the position polling (system clock by default).</param>
    public PlayerViewModel(ICdPlayer player, AppSettings settings, Func<Task<IDisposable>> suspendMonitor,
                           Localizer? loc = null, Action<string>? diagnostics = null, TimeProvider? time = null)
    {
        _player = player;
        _settings = settings;
        _suspendMonitor = suspendMonitor;
        _loc = loc ?? Localizer.Instance;
        _diagnostics = diagnostics ?? (m => Trace.TraceWarning(m));
        _time = time ?? TimeProvider.System;

        _player.StateChanged += OnPlayerStateChanged;
        _player.CdTextLoaded += OnPlayerCdTextLoaded;
        _player.Alert += OnPlayerAlert;
        _loc.LanguageChanged += OnLanguageChanged;
        UpdateLcdLines();
    }

    /// <summary>Tracks of the disc (audio and data), in TOC order.</summary>
    public ObservableCollection<PlayerTrackRow> Rows { get; } = [];

    /// <summary>Player state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying), nameof(IsPaused), nameof(IsStopped), nameof(HasAudio))]
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand), nameof(StopCommand), nameof(NextCommand),
                                nameof(PreviousCommand), nameof(BackCommand), nameof(ForwardCommand),
                                nameof(IntroScanCommand), nameof(AcrossChangesCommand), nameof(EjectCommand))]
    private PlayerState state = PlayerState.NoDisc;

    /// <summary>Playing (the play/pause button shows pause).</summary>
    public bool IsPlaying => State == PlayerState.Playing;

    /// <summary>Paused (LCD pause glyph).</summary>
    public bool IsPaused => State == PlayerState.Paused;

    /// <summary>Stopped with an audio disc loaded (LCD stop glyph).</summary>
    public bool IsStopped => State == PlayerState.Stopped;

    /// <summary>An audio disc is loaded: the transport is enabled.</summary>
    public bool HasAudio => State is PlayerState.Stopped or PlayerState.Playing or PlayerState.Paused;

    /// <summary>Track being heard (or selected), two digits; <c>--</c> without one.</summary>
    [ObservableProperty]
    private string trackNumberText = "--";

    /// <summary>Elapsed / length of the track, <c>mm:ss / mm:ss</c>.</summary>
    [ObservableProperty]
    private string timeText = NoTime + " / " + NoTime;

    /// <summary>LCD status line: <c>PLAY · TRACK 03</c>, <c>NO DISC</c>, <c>NOT AN AUDIO CD</c>...</summary>
    [ObservableProperty]
    private string statusText = "";

    /// <summary>Elapsed time of the track, <c>mm:ss</c> (<c>--:--</c> without one): the LCD's big digits.</summary>
    [ObservableProperty]
    private string elapsedText = NoTime;

    /// <summary>Length of the track, <c>mm:ss</c> (<c>--:--</c> without one).</summary>
    [ObservableProperty]
    private string lengthText = NoTime;

    /// <summary>LCD disc length, <c>DISC 41:07</c>; empty without an audio disc.</summary>
    [ObservableProperty]
    private string discText = "";

    /// <summary>Length of the audio part of the disc, <c>mm:ss</c>; empty without one.</summary>
    [ObservableProperty]
    private string discLengthText = "";

    /// <summary>"Performer — Title" of the current track (album performer when the track has none).</summary>
    [ObservableProperty]
    private string titleLine = "";

    /// <summary>The disc has CD-Text.</summary>
    [ObservableProperty]
    private bool hasCdText;

    /// <summary>Elapsed fraction of the current track, 0–1 (progress bar).</summary>
    [ObservableProperty]
    private double trackFraction;

    /// <summary>Alert shown on the LCD for <see cref="AlertDuration"/>; empty otherwise.</summary>
    [ObservableProperty]
    private string alertText = "";

    /// <summary>Scan badge: empty, <c>INTRO</c> or <c>ACROSS</c>.</summary>
    [ObservableProperty]
    private string modeBadge = "";

    /// <summary>Enters Play mode: applies the options, loads the disc and starts reading the position.</summary>
    public async Task EnterAsync()
    {
        if (_disposed) return;
        _entered = true;
        ApplyOptions();
        _pollTimer ??= _time.CreateTimer(_ => Guarded(() => OnUi(RefreshPosition)), null,
                                         PositionPollInterval, PositionPollInterval);
        await LoadAsync();
    }

    /// <summary>Leaves Play mode: stops, unloads the disc (restoring the read speed) and releases the monitor.</summary>
    public async Task LeaveAsync()
    {
        _entered = false;
        _pollTimer?.Dispose();
        _pollTimer = null;
        _loadCts?.Cancel();
        try
        {
            await _player.UnloadAsync();
        }
        catch (Exception ex)
        {
            Log($"Player unload failed: {ex.Message}");
        }

        Guarded(Refresh);
    }

    /// <summary>The drive's medium changed (monitor running: paused, stopped or no disc): reloads TOC and CD-Text.</summary>
    public async Task OnMediaChangedAsync()
    {
        if (!_entered || _disposed) return;
        await LoadAsync();
    }

    /// <summary>Copies the Intro scan and Across changes durations from the settings to the player.</summary>
    public void ApplyOptions()
    {
        var o = _player.Options;
        if (o.IntroSeconds != _settings.IntroScanSeconds || o.AcrossSeconds != _settings.AcrossChangeSeconds)
        {
            _player.Options = o with { IntroSeconds = _settings.IntroScanSeconds, AcrossSeconds = _settings.AcrossChangeSeconds };
        }
    }

    /// <summary>Moves to <paramref name="fraction"/> (0–1) of the current track (progress bar click or drag).</summary>
    public void SeekToFraction(double fraction)
    {
        if (!HasAudio || _player.Toc is not { } toc || double.IsNaN(fraction)) return;
        var track = toc.Tracks.FirstOrDefault(t => t.Number == _currentTrack && t.IsAudio);
        if (track is null || track.EndLba <= track.StartLba) return;
        var span = track.EndLba - track.StartLba;
        var lba = track.StartLba + (long)(span * Math.Clamp(fraction, 0, 1));
        _player.SeekTo(Math.Min(lba, track.EndLba - 1));
    }

    /// <summary>Plays or pauses.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void PlayPause()
    {
        if (State == PlayerState.Playing) _player.Pause();
        else _player.Play();
    }

    /// <summary>Stops at the start of the selected track.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void Stop() => _player.Stop();

    /// <summary>Next track (next segment in a scan).</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void Next() => _player.Next();

    /// <summary>Previous track, or the start of the current one after 3 s (previous segment in a scan).</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void Previous() => _player.Previous();

    /// <summary>Back 5 s.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void Back() => _player.Skip(-SkipStep);

    /// <summary>Forward 5 s.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void Forward() => _player.Skip(SkipStep);

    /// <summary>Starts Intro scan from the selected track.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void IntroScan()
    {
        ApplyOptions();
        _player.StartScan(PlayMode.IntroScan);
    }

    /// <summary>Starts Across changes from the selected track.</summary>
    [RelayCommand(CanExecute = nameof(HasAudio))]
    private void AcrossChanges()
    {
        ApplyOptions();
        _player.StartScan(PlayMode.AcrossChanges);
    }

    /// <summary>Stops and ejects the disc.</summary>
    [RelayCommand(CanExecute = nameof(CanEject))]
    private async Task EjectAsync()
    {
        try
        {
            await _player.EjectAsync();
        }
        catch (Exception ex)
        {
            Log($"Player eject failed: {ex.Message}");
        }
    }

    private bool CanEject() => State != PlayerState.Loading;

    /// <summary>Plays the track of <paramref name="row"/> (double click); data tracks are never played.</summary>
    [RelayCommand]
    private void PlayRow(PlayerTrackRow? row)
    {
        if (row is null || row.IsData || !HasAudio) return;
        _player.PlayTrack(row.Number);
    }

    /// <summary>Plays <paramref name="track"/> ("Listen now?" after a burn starts track 1).</summary>
    public void PlayTrack(int track)
    {
        if (_disposed || track <= 0) return;
        _player.PlayTrack(track);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _entered = false;
        _player.StateChanged -= OnPlayerStateChanged;
        _player.CdTextLoaded -= OnPlayerCdTextLoaded;
        _player.Alert -= OnPlayerAlert;
        _loc.LanguageChanged -= OnLanguageChanged;
        _pollTimer?.Dispose();
        _alertTimer?.Dispose();
        _loadCts?.Cancel();
        _wantSuspended = false; // a pending acquire releases its scope when it completes
        var scope = _monitorScope;
        _monitorScope = null;
        scope?.Dispose();
    }

    private async Task LoadAsync()
    {
        // A newer load supersedes an older one. The old source is only cancelled, not disposed: the player may still
        // hold its token.
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _loadsInFlight++; // the TOC read runs with the monitor suspended too
        SyncMonitor();
        try
        {
            await _monitorOp;
            await _player.LoadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log($"Player load failed: {ex.Message}");
        }
        finally
        {
            _loadsInFlight--;
            Guarded(Refresh);
        }
    }

    // --- Player events (worker threads) ---

    private void OnPlayerStateChanged(object? sender, EventArgs e) => Guarded(() => OnUi(Refresh));

    private void OnPlayerCdTextLoaded(object? sender, EventArgs e) => Guarded(() => OnUi(() =>
    {
        ApplyRowTexts();
        RefreshPosition();
        SyncMonitor(); // the CD-Text read is over: the monitor may poll again
    }));

    private void OnPlayerAlert(object? sender, PlayerAlert alert) => Guarded(() =>
    {
        LogAlert(alert, _player.Position);
        OnUi(() =>
        {
            ShowAlert(alert);
            if (alert == PlayerAlert.DiscLost && _entered && !_disposed)
            {
                // The removal or change was seen by the player's read, which may have consumed the unit attention the
                // monitor would have reported: load once, so a disc present (a changed one) is not left as NO DISC.
                _ = LoadAsync();
            }
        });
    });

    private void OnLanguageChanged(object? sender, EventArgs e) => Guarded(() => OnUi(() =>
    {
        ApplyRowTexts();
        RefreshPosition();
    }));

    // --- UI-thread updates ---

    private void Refresh()
    {
        if (_disposed) return;
        var toc = _player.Toc;
        if (!ReferenceEquals(toc, _rowsToc)) RebuildRows(toc);
        State = _player.State;
        ModeBadge = _player.Mode switch
        {
            PlayMode.IntroScan => "INTRO",
            PlayMode.AcrossChanges => "ACROSS",
            _ => "",
        };
        RefreshPosition();
        SyncMonitor();
    }

    private void RebuildRows(DiscToc? toc)
    {
        _rowsToc = toc;
        Rows.Clear();
        if (toc is null)
        {
            DiscLengthText = "";
            return;
        }

        foreach (var t in toc.Tracks)
        {
            Rows.Add(new PlayerTrackRow
            {
                Number = t.Number,
                IsData = !t.IsAudio,
                Start = Mmss(t.StartLba),
                Length = Mmss(t.EndLba - t.StartLba),
            });
        }

        var audio = toc.AudioTracks;
        DiscLengthText = audio.Count > 0 ? Mmss(audio[^1].EndLba) : "";
        ApplyRowTexts();
    }

    private void ApplyRowTexts()
    {
        var text = _player.CdText;
        HasCdText = text.Count > 0;
        text.TryGetValue((CdTextField.Performer, 0), out var albumPerformer);
        foreach (var row in Rows)
        {
            if (row.IsData)
            {
                row.Title = _loc["PlayDataTrack"];
                row.Performer = "";
                continue;
            }

            row.Title = text.TryGetValue((CdTextField.Title, row.Number), out var title) && !string.IsNullOrWhiteSpace(title)
                ? title
                : _loc.Format("PlayTrackN", row.Number);
            row.Performer = text.TryGetValue((CdTextField.Performer, row.Number), out var performer)
                            && !string.IsNullOrWhiteSpace(performer)
                ? performer
                : albumPerformer ?? "";
        }
    }

    private void RefreshPosition()
    {
        if (_disposed) return;
        var pos = _player.Position;
        _currentTrack = _rowsToc is null ? 0 : pos is { Track: > 0 } ? pos.Track : _player.SelectedTrack;
        TrackNumberText = _currentTrack > 0 ? _currentTrack.ToString("00", CultureInfo.InvariantCulture) : "--";
        ElapsedText = pos is null ? NoTime : Mmss(pos.InTrack);
        LengthText = pos is null ? NoTime : Mmss(pos.TrackLength);
        TimeText = ElapsedText + " / " + LengthText;
        TrackFraction = pos is null || pos.TrackLength <= TimeSpan.Zero
            ? 0
            : Math.Clamp(pos.InTrack / pos.TrackLength, 0, 1);

        var heard = State is PlayerState.Playing or PlayerState.Paused;
        PlayerTrackRow? current = null;
        foreach (var row in Rows)
        {
            if (row.Number == _currentTrack) current = row;
            row.IsPlaying = heard && row.Number == _currentTrack && !row.IsData;
        }

        TitleLine = current is null
            ? ""
            : string.Join(" — ", new[] { current.Performer, current.Title }.Where(s => !string.IsNullOrEmpty(s)));
        UpdateLcdLines();
    }

    private void UpdateLcdLines()
    {
        StatusText = State switch
        {
            PlayerState.NoDisc => _loc["LcdNoDisc"],
            PlayerState.NotAudio => _loc["LcdNotAudio"],
            PlayerState.Loading => _loc["LcdPlayLoading"],
            _ => _loc.Format("LcdPlayTrack", _loc[State switch
            {
                PlayerState.Playing => "LcdPlayPlaying",
                PlayerState.Paused => "LcdPlayPaused",
                _ => "LcdPlayStopped",
            }], TrackNumberText),
        };
        DiscText = DiscLengthText.Length == 0 ? "" : _loc.Format("LcdPlayDisc", DiscLengthText);
    }

    private void ShowAlert(PlayerAlert alert)
    {
        if (_disposed) return;
        AlertText = _loc[alert switch
        {
            PlayerAlert.ReadError => "LcdReadError",
            PlayerAlert.SlowRead => "LcdSlowRead",
            PlayerAlert.Underrun => "LcdBuf",
            PlayerAlert.NoOutput => "LcdNoOutput",
            _ => "LcdNoDisc",
        }];
        var generation = ++_alertGeneration;
        _alertTimer?.Dispose();
        _alertTimer = _time.CreateTimer(_ => Guarded(() => OnUi(() =>
        {
            if (generation == _alertGeneration) AlertText = "";
        })), null, AlertDuration, Timeout.InfiniteTimeSpan);
    }

    // --- Monitor coordination (design §6.3) ---

    /// <summary>
    /// Holds a monitor suspension while playing, loading or with the CD-Text still to be read; releases it otherwise.
    /// Operations run in order.
    /// </summary>
    private void SyncMonitor()
    {
        var want = !_disposed && (_loadsInFlight > 0 || State is PlayerState.Playing or PlayerState.Loading
                                  || HasAudio && _player.CdTextPending);
        if (want == _wantSuspended) return;
        _wantSuspended = want;
        _monitorOp = ApplyMonitorAsync(_monitorOp);
    }

    private async Task ApplyMonitorAsync(Task previous)
    {
        await previous; // never faults
        try
        {
            if (_wantSuspended && _monitorScope is null)
            {
                var scope = await _suspendMonitor();
                if (_wantSuspended) _monitorScope = scope;
                else scope.Dispose();
            }
            else if (!_wantSuspended && _monitorScope is { } scope)
            {
                _monitorScope = null;
                scope.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log($"Player monitor suspension failed: {ex.Message}");
        }
    }

    // --- Helpers ---

    private void LogAlert(PlayerAlert alert, PlayerPosition? p)
    {
        var cause = alert switch
        {
            PlayerAlert.ReadError => "disc problem: unreadable sectors played as silence",
            PlayerAlert.SlowRead => "disc problem: buffer ran dry during a READ CD, output paused to refill",
            PlayerAlert.Underrun => "APPLICATION problem: buffer ran dry with no READ CD in progress, investigate",
            PlayerAlert.NoOutput => "audio output device lost, playback paused",
            _ => "disc removed or changed during playback",
        };
        var where = p is null
            ? "no position"
            : $"track {p.Track}, {Mmss(p.InTrack)} of {Mmss(p.TrackLength)}, LBA {p.Lba}";
        var read = alert == PlayerAlert.SlowRead
            ? string.Create(CultureInfo.InvariantCulture,
                            $", READ CD in progress for {_player.SlowReadElapsed.TotalSeconds:0.0} s")
            : "";
        Log($"Player alert {alert} ({cause}) at {where}{read}");
    }

    private void Log(string message)
    {
        try
        {
            _diagnostics(message);
        }
        catch
        {
            // The diagnostic sink must never break playback.
        }
    }

    /// <summary>Runs <paramref name="a"/> and logs any exception instead of letting it reach the caller's thread.</summary>
    private void Guarded(Action a)
    {
        try
        {
            a();
        }
        catch (Exception ex)
        {
            Log($"PlayerViewModel handler failed: {ex}");
        }
    }

    private void OnUi(Action a)
    {
        if (_ui is null || SynchronizationContext.Current == _ui) a();
        else _ui.Post(_ => Guarded(a), null);
    }

    private static string Mmss(long sectors) => Mmss(TimeSpan.FromTicks(sectors * TimeSpan.TicksPerSecond / SectorsPerSecond));

    private static string Mmss(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return ((int)t.TotalMinutes).ToString("00", CultureInfo.InvariantCulture) + ":"
               + t.Seconds.ToString("00", CultureInfo.InvariantCulture);
    }
}
