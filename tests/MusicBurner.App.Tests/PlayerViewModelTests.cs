using System.Globalization;
using MusicBurner.App.Localization;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Play;

namespace MusicBurner.App.Tests;

public sealed class PlayerViewModelTests : IDisposable
{
    private readonly FakeCdPlayer _player = new();
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly ManualTimeProvider _time = new();
    private readonly List<string> _diag = [];
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private int _openScopes;
    private int _scopesTaken;
    private PlayerViewModel? _vm;

    public PlayerViewModelTests() => Localizer.Instance.Language = "en";

    public void Dispose()
    {
        _vm?.Dispose();
        Localizer.Instance.Language = _previousLanguage;
    }

    /// <summary>Audio tracks 1–3 (2:00, 3:41, 1:00) and a data track 4 (CD-Extra).</summary>
    private static DiscToc MixedToc() => new(
    [
        new TocTrack(1, 0, true, 9000),
        new TocTrack(2, 9000, true, 9000 + 221 * 75),
        new TocTrack(3, 9000 + 221 * 75, true, 9000 + 221 * 75 + 4500),
        new TocTrack(4, 50000, false, 60000),
    ], 60000);

    private PlayerViewModel Create()
    {
        _vm = NoUiContext.Create(() => new PlayerViewModel(_player, _settings, SuspendMonitor, Localizer.Instance,
                                                            _diag.Add, _time));
        return _vm;
    }

    private Task<IDisposable> SuspendMonitor()
    {
        _openScopes++;
        _scopesTaken++;
        return Task.FromResult<IDisposable>(new Scope(() => _openScopes--));
    }

    private async Task<PlayerViewModel> EnteredAsync(DiscToc? toc = null)
    {
        _player.NextToc = toc ?? MixedToc();
        var vm = Create();
        await vm.EnterAsync();
        return vm;
    }

    [Fact]
    public async Task Rows_show_track_n_until_cdtext_arrives()
    {
        var vm = await EnteredAsync();

        vm.Rows.Select(r => r.Number).Should().Equal(1, 2, 3, 4);
        vm.Rows[0].Title.Should().Be("Track 1");
        vm.Rows[2].Title.Should().Be("Track 3");
        vm.Rows.Take(3).Should().OnlyContain(r => r.Performer == "");
        vm.Rows[1].Start.Should().Be("02:00");
        vm.Rows[1].Length.Should().Be("03:41");
        vm.HasCdText.Should().BeFalse();
        vm.DiscLengthText.Should().Be("06:41");
    }

    [Fact]
    public async Task Cdtext_fills_titles_and_album_performer_fallback()
    {
        var vm = await EnteredAsync();

        _player.RaiseCdText(new Dictionary<(CdTextField, int), string>
        {
            [(CdTextField.Performer, 0)] = "Album Artist",
            [(CdTextField.Title, 0)] = "Album",
            [(CdTextField.Title, 1)] = "One",
            [(CdTextField.Title, 2)] = "Two",
            [(CdTextField.Performer, 2)] = "Guest",
        });

        vm.HasCdText.Should().BeTrue();
        vm.Rows[0].Title.Should().Be("One");
        vm.Rows[0].Performer.Should().Be("Album Artist");
        vm.Rows[1].Title.Should().Be("Two");
        vm.Rows[1].Performer.Should().Be("Guest");
        vm.Rows[2].Title.Should().Be("Track 3", "a track without a CD-Text title keeps the placeholder");
        vm.Rows[2].Performer.Should().Be("Album Artist");
        vm.TitleLine.Should().Be("Album Artist — One", "the selected track is track 1");
    }

    [Fact]
    public async Task Data_track_row_is_marked_and_not_playable()
    {
        var vm = await EnteredAsync();
        var data = vm.Rows.Single(r => r.Number == 4);

        data.IsData.Should().BeTrue();
        data.Title.Should().Be("Data");
        vm.PlayRowCommand.Execute(data);
        _player.PlayedTracks.Should().BeEmpty();

        vm.PlayRowCommand.Execute(vm.Rows[1]);
        _player.PlayedTracks.Should().Equal(2);
    }

    [Fact]
    public async Task Monitor_suspended_only_while_playing()
    {
        var vm = await EnteredAsync();
        _openScopes.Should().Be(0, "stopped after loading");
        _scopesTaken.Should().Be(1, "the TOC read itself runs with the monitor suspended");

        _player.SetState(PlayerState.Playing);
        _openScopes.Should().Be(1);
        _player.SetState(PlayerState.Playing);
        _openScopes.Should().Be(1, "one scope, not one per event");

        _player.SetState(PlayerState.Paused);
        _openScopes.Should().Be(0);

        _player.SetState(PlayerState.Loading);
        _openScopes.Should().Be(1);
        _player.SetState(PlayerState.NoDisc);
        _openScopes.Should().Be(0);

        _player.SetState(PlayerState.Playing);
        await vm.LeaveAsync();
        _openScopes.Should().Be(0);
        _player.Unloaded.Should().BeTrue();
    }

    [Fact]
    public async Task Monitor_stays_suspended_until_the_cdtext_is_read()
    {
        _player.CdTextPendingAfterLoad = true;
        await EnteredAsync();
        _openScopes.Should().Be(1, "the player reads the CD-Text while stopped");
        _scopesTaken.Should().Be(1, "the suspension of the TOC read is kept, with no gap");

        _player.SetState(PlayerState.Playing);
        _player.SetState(PlayerState.Paused);
        _openScopes.Should().Be(1, "paused, the CD-Text is still to be read");

        _player.RaiseCdText(new Dictionary<(CdTextField, int), string>());

        _openScopes.Should().Be(0);
        _scopesTaken.Should().Be(1);
    }

    [Fact]
    public async Task Disc_lost_alert_reloads_the_disc_once()
    {
        var vm = await EnteredAsync();
        _player.SetState(PlayerState.Playing);
        _player.NextToc = new DiscToc([new TocTrack(1, 0, true, 7500)], 7500); // a disc changed during playback
        _player.SetState(PlayerState.NoDisc);

        _player.RaiseAlert(PlayerAlert.DiscLost);

        _player.LoadCalls.Should().Be(2);
        vm.State.Should().Be(PlayerState.Stopped);
        vm.Rows.Should().ContainSingle();

        _player.RaiseAlert(PlayerAlert.ReadError);
        _player.LoadCalls.Should().Be(2, "only a lost disc reloads");
    }

    [Fact]
    public async Task Slow_read_log_has_the_read_time()
    {
        await EnteredAsync();
        _player.Position = new PlayerPosition(2, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(221), 11250);
        _player.SlowReadElapsed = TimeSpan.FromSeconds(3.2);

        _player.RaiseAlert(PlayerAlert.SlowRead);

        _diag.Should().ContainSingle(l => l.Contains("SlowRead") && l.Contains("LBA 11250")
                                          && l.Contains("READ CD in progress for 3.2 s"));
    }

    [Fact]
    public async Task Media_change_while_paused_reloads_disc()
    {
        var vm = await EnteredAsync();
        _player.SetState(PlayerState.Paused);
        _player.NextToc = new DiscToc([new TocTrack(1, 0, true, 7500), new TocTrack(2, 7500, true, 15000)], 15000);

        await vm.OnMediaChangedAsync();

        _player.LoadCalls.Should().Be(2);
        vm.Rows.Select(r => r.Number).Should().Equal(1, 2);
        vm.Rows[1].Length.Should().Be("01:40");
        _openScopes.Should().Be(0);
    }

    [Fact]
    public async Task Alert_text_clears_after_4s()
    {
        var vm = await EnteredAsync();
        _player.Position = new PlayerPosition(2, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(221), 11250);

        _player.RaiseAlert(PlayerAlert.SlowRead);

        vm.AlertText.Should().Be("SLOW READ");
        _diag.Should().ContainSingle(l => l.Contains("SlowRead") && l.Contains("track 2") && l.Contains("11250"));
        _time.Advance(TimeSpan.FromSeconds(3.9));
        vm.AlertText.Should().Be("SLOW READ");
        _time.Advance(TimeSpan.FromSeconds(0.2));
        vm.AlertText.Should().Be("");

        _player.RaiseAlert(PlayerAlert.ReadError);
        vm.AlertText.Should().Be("READ ERR");
        _time.Advance(TimeSpan.FromSeconds(3));
        _player.RaiseAlert(PlayerAlert.Underrun);
        _time.Advance(TimeSpan.FromSeconds(3));
        vm.AlertText.Should().Be("BUF", "a new alert restarts the 4 s");
        _time.Advance(TimeSpan.FromSeconds(1.1));
        vm.AlertText.Should().Be("");
    }

    [Fact]
    public async Task Time_text_format()
    {
        var vm = await EnteredAsync();
        _player.Position = new PlayerPosition(3, TimeSpan.FromSeconds(84), TimeSpan.FromSeconds(221), 30000);

        _player.SetState(PlayerState.Playing);

        vm.TimeText.Should().Be("01:24 / 03:41");
        vm.TrackNumberText.Should().Be("03");
        vm.TrackFraction.Should().BeApproximately(84.0 / 221, 1e-9);
        vm.Rows.Single(r => r.IsPlaying).Number.Should().Be(3);

        _player.Position = _player.Position with { InTrack = TimeSpan.FromSeconds(85) };
        _time.Advance(TimeSpan.FromSeconds(1));
        vm.TimeText.Should().Be("01:25 / 03:41", "the position is polled while entered");
    }

    [Fact]
    public async Task Lcd_lines_follow_the_state()
    {
        var vm = Create();
        vm.StatusText.Should().Be("NO DISC");
        vm.ElapsedText.Should().Be("--:--");
        vm.LengthText.Should().Be("--:--");
        vm.DiscText.Should().Be("");

        _player.NextToc = MixedToc();
        await vm.EnterAsync();
        vm.StatusText.Should().Be("STOP · TRACK 01");
        vm.IsStopped.Should().BeTrue();
        vm.DiscText.Should().Be("DISC 06:41");

        _player.Position = new PlayerPosition(2, TimeSpan.FromSeconds(84), TimeSpan.FromSeconds(221), 15300);
        _player.SetState(PlayerState.Playing);
        vm.StatusText.Should().Be("PLAY · TRACK 02");
        vm.ElapsedText.Should().Be("01:24");
        vm.LengthText.Should().Be("03:41");

        _player.SetState(PlayerState.Paused);
        vm.StatusText.Should().Be("PAUSE · TRACK 02");
        vm.IsPaused.Should().BeTrue();

        Localizer.Instance.Language = "es";
        vm.StatusText.Should().Be("PAUSA · PISTA 02");
        vm.DiscText.Should().Be("DISCO 06:41");
        Localizer.Instance.Language = "en";

        _player.NextToc = new DiscToc([new TocTrack(1, 0, false, 9000)], 9000);
        await vm.OnMediaChangedAsync();
        vm.StatusText.Should().Be("NOT AN AUDIO CD");
    }

    [Fact]
    public async Task Options_are_applied_on_enter_and_on_request()
    {
        _settings.IntroScanSeconds = 12;
        _settings.AcrossChangeSeconds = 7;
        var vm = await EnteredAsync();
        _player.Options.IntroSeconds.Should().Be(12);
        _player.Options.AcrossSeconds.Should().Be(7);

        _settings.IntroScanSeconds = 20;
        vm.ApplyOptions();
        _player.Options.IntroSeconds.Should().Be(20);
    }

    [Fact]
    public async Task Mode_badge_and_scan_commands()
    {
        var vm = await EnteredAsync();
        vm.ModeBadge.Should().Be("");

        vm.IntroScanCommand.Execute(null);
        _player.Scans.Should().Equal(PlayMode.IntroScan);
        _player.SetMode(PlayMode.IntroScan);
        vm.ModeBadge.Should().Be("INTRO");

        vm.AcrossChangesCommand.Execute(null);
        _player.SetMode(PlayMode.AcrossChanges);
        vm.ModeBadge.Should().Be("ACROSS");
    }

    [Fact]
    public async Task Handler_exceptions_do_not_reach_the_player_thread()
    {
        var vm = await EnteredAsync();
        vm.PropertyChanged += (_, _) => throw new InvalidOperationException("boom");

        var act = () => _player.SetState(PlayerState.Playing);

        act.Should().NotThrow();
        _diag.Should().Contain(l => l.Contains("boom"));
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose()
        {
            _dispose?.Invoke();
            _dispose = null;
        }
    }

    /// <summary>Time that moves only through <see cref="Advance"/>; timers fire inline when their due time passes.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.UtcTicks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_timers) _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            var end = _now + delta;
            while (true)
            {
                ManualTimer? next;
                lock (_timers)
                {
                    next = _timers.Where(t => t.Due is { } d && d <= end).MinBy(t => t.Due);
                }

                if (next is null) break;
                _now = next.Due!.Value;
                next.Fire();
            }

            _now = end;
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            private TimeSpan _period;

            public DateTimeOffset? Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                _period = period;
                return true;
            }

            public void Fire()
            {
                Due = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : Due + _period;
                callback(state);
            }

            public void Dispose()
            {
                Due = null;
                lock (owner._timers) owner._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
