using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Services;

/// <summary>Drive and medium read by <see cref="DriveMonitor"/>.</summary>
/// <param name="Drive">Selected recorder, or null without drives.</param>
/// <param name="Media">Medium, or null (no disc, unreadable, or no drive).</param>
public sealed record MediaSnapshot(DriveId? Drive, MediaInfo? Media);

/// <summary>
/// Watches the selected recorder (spec §9.1): polls its medium every <see cref="Interval"/> (2 s) off the UI thread and
/// raises <see cref="MediaChanged"/> when the drive or the medium changes. Polling is suspended while a burn, erase or
/// verify holds the drive (<see cref="SuspendAsync"/>): the medium query issues MODE SELECT, which must never reach a
/// drive that is writing.
/// </summary>
public sealed class DriveMonitor : IDisposable
{
    /// <summary>Default polling period.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);

    private readonly DriveMediaSource _source;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private int _suspended;
    private MediaSnapshot? _last;
    private Task? _loop;

    /// <summary>Creates the monitor; call <see cref="Start"/> to begin polling.</summary>
    public DriveMonitor(DriveMediaSource source, AppSettings settings, TimeSpan? interval = null)
    {
        _source = source;
        _settings = settings;
        Interval = interval ?? DefaultInterval;
        source.Drives.DrivesChanged += (_, _) => _ = PollAsync();
    }

    /// <summary>Polling period.</summary>
    public TimeSpan Interval { get; }

    /// <summary>Medium source used by the monitor.</summary>
    public DriveMediaSource Source => _source;

    /// <summary>Latest snapshot read (null before the first query).</summary>
    public MediaSnapshot? Last => Volatile.Read(ref _last);

    /// <summary>True while at least one <see cref="SuspendAsync"/> scope is open.</summary>
    public bool IsSuspended => Volatile.Read(ref _suspended) > 0;

    /// <summary>Raised (on a worker thread) when the selected drive or its medium changed.</summary>
    public event EventHandler<MediaSnapshot>? MediaChanged;

    /// <summary>Starts the 2-second polling loop (idempotent).</summary>
    public void Start() => _loop ??= Task.Run(LoopAsync);

    /// <summary>Reads the selected drive's medium now, unless suspended (then the last snapshot is returned).</summary>
    public async Task<MediaSnapshot> QueryAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsSuspended) return _last ?? new MediaSnapshot(_source.Select(_settings), null);
            var drive = _source.Select(_settings);
            var media = drive is null ? null : await Task.Run(() => _source.Query(drive)).ConfigureAwait(false);
            return Publish(new MediaSnapshot(drive, media));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Suspends polling until the returned scope is disposed. Completes once any query in flight has finished, so the
    /// caller owns the drive afterwards.
    /// </summary>
    public async Task<IDisposable> SuspendAsync()
    {
        Interlocked.Increment(ref _suspended);
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
        return new Resume(this);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task PollAsync()
    {
        try
        {
            if (!IsSuspended) await QueryAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Drive poll failed: {ex.Message}");
        }
    }

    private async Task LoopAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            await PollAsync().ConfigureAwait(false);
            try
            {
                await Task.Delay(Interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Records <paramref name="snap"/> and raises <see cref="MediaChanged"/> when it differs from the last snapshot.
    /// An unchanged reading keeps the last snapshot instance and returns it: listeners compare the snapshot they got
    /// with <see cref="Last"/> by reference to drop stale events, so replacing it with an equal copy would make the
    /// one event that announced the change look stale for good.
    /// </summary>
    private MediaSnapshot Publish(MediaSnapshot snap)
    {
        var last = _last;
        if (last is not null && last.Drive == snap.Drive && DriveMediaSource.SameMedia(last.Media, snap.Media)) return last;
        Volatile.Write(ref _last, snap);
        System.Diagnostics.Trace.TraceInformation(
            $"Drive monitor: drive {snap.Drive?.DisplayName ?? "(none)"}, medium {snap.Media?.Kind.ToString() ?? "(none)"} {snap.Media?.State.ToString()}.");
        MediaChanged?.Invoke(this, snap);
        return snap;
    }

    private sealed class Resume(DriveMonitor owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref owner._suspended);
        }
    }
}
