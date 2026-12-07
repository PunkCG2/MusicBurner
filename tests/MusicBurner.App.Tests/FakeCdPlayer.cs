using MusicBurner.Core.Model;
using MusicBurner.Optical.Play;

namespace MusicBurner.App.Tests;

/// <summary>Scriptable <see cref="ICdPlayer"/>: tests set the state and raise the events synchronously.</summary>
internal sealed class FakeCdPlayer : ICdPlayer
{
    private IReadOnlyDictionary<(CdTextField, int), string> _cdText = new Dictionary<(CdTextField, int), string>();

    public DiscToc? NextToc { get; set; }

    public int LoadCalls { get; private set; }

    public bool Unloaded { get; private set; }

    public List<int> PlayedTracks { get; } = [];

    public List<PlayMode> Scans { get; } = [];

    public PlayerState State { get; private set; } = PlayerState.NoDisc;

    public DiscToc? Toc { get; private set; }

    public IReadOnlyDictionary<(CdTextField, int), string> CdText => _cdText;

    public PlayMode Mode { get; private set; }

    public bool CdTextPending { get; set; }

    /// <summary>Value of <see cref="CdTextPending"/> after a load of an audio disc (the real player reads it later).</summary>
    public bool CdTextPendingAfterLoad { get; set; }

    public TimeSpan SlowReadElapsed { get; set; }

    public int SelectedTrack { get; set; } = 1;

    public PlayerPosition? Position { get; set; }

    public CdPlayerOptions Options { get; set; } = new();

    public event EventHandler? StateChanged;

    public event EventHandler? CdTextLoaded;

    public event EventHandler<PlayerAlert>? Alert;

    /// <summary>When set, a load starts only once this task completes (the player still entering).</summary>
    public Task? LoadGate { get; set; }

    public async Task LoadAsync(CancellationToken ct)
    {
        if (LoadGate is { } gate) await gate;
        LoadCalls++;
        Unloaded = false;
        _cdText = new Dictionary<(CdTextField, int), string>();
        Toc = NextToc;
        State = Toc is null ? PlayerState.NoDisc : Toc.HasAudio ? PlayerState.Stopped : PlayerState.NotAudio;
        CdTextPending = CdTextPendingAfterLoad && State == PlayerState.Stopped;
        SelectedTrack = 1;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetState(PlayerState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetMode(PlayMode mode)
    {
        Mode = mode;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseCdText(IReadOnlyDictionary<(CdTextField, int), string> text)
    {
        _cdText = text;
        CdTextPending = false;
        CdTextLoaded?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseAlert(PlayerAlert alert) => Alert?.Invoke(this, alert);

    public void Play() { }

    public void Pause() { }

    public void Stop() { }

    public void PlayTrack(int track) => PlayedTracks.Add(track);

    public void Next() { }

    public void Previous() { }

    public void Skip(TimeSpan delta) { }

    public void SeekTo(long lba) { }

    public void StartScan(PlayMode mode) => Scans.Add(mode);

    /// <summary>When set, an unload completes only once this task completes (the reader thread still releasing the drive).</summary>
    public Task? UnloadGate { get; set; }

    /// <summary>Loaded and not unloaded since: the player holds the drive.</summary>
    public bool HoldsDrive => !Unloaded && LoadCalls > 0;

    public async Task UnloadAsync()
    {
        if (UnloadGate is { } gate) await gate;
        Unloaded = true;
        Toc = null;
        Position = null;
        SetState(PlayerState.NoDisc);
    }

    public Task EjectAsync() => UnloadAsync();

    public void Dispose() { }
}
