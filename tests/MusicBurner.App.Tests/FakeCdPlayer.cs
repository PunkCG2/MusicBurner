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

    public int SelectedTrack { get; set; } = 1;

    public PlayerPosition? Position { get; set; }

    public CdPlayerOptions Options { get; set; } = new();

    public event EventHandler? StateChanged;

    public event EventHandler? CdTextLoaded;

    public event EventHandler<PlayerAlert>? Alert;

    public Task LoadAsync(CancellationToken ct)
    {
        LoadCalls++;
        Unloaded = false;
        _cdText = new Dictionary<(CdTextField, int), string>();
        Toc = NextToc;
        State = Toc is null ? PlayerState.NoDisc : Toc.HasAudio ? PlayerState.Stopped : PlayerState.NotAudio;
        SelectedTrack = 1;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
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

    public Task UnloadAsync()
    {
        Unloaded = true;
        Toc = null;
        Position = null;
        SetState(PlayerState.NoDisc);
        return Task.CompletedTask;
    }

    public Task EjectAsync() => UnloadAsync();

    public void Dispose() { }
}
