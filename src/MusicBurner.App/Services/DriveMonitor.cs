using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Services;

/// <summary>Drive and medium read by <see cref="DriveMonitor"/>.</summary>
/// <param name="Drive">Selected recorder, or null without drives.</param>
/// <param name="Media">Medium, or null (no disc, unreadable, or no drive).</param>
public sealed record MediaSnapshot(DriveId? Drive, MediaInfo? Media);

/// <summary>
/// Watches the selected recorder (spec §9.1): every <see cref="Interval"/> (2 s), off the UI thread, it asks the drive
/// whether the medium changed (TEST UNIT READY + GET EVENT STATUS NOTIFICATION) and reads the full medium information
/// only on the first poll or a change (<see cref="PollOnceAsync"/>); it raises <see cref="MediaChanged"/> when the drive
/// or the medium changes. <see cref="QueryAsync"/> always reads in full. Polling is suspended while a burn, erase or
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
    private int _drivesChanged;
    private MediaSnapshot? _last;
    private Task? _loop;

    /// <summary>Creates the monitor; call <see cref="Start"/> to begin polling.</summary>
    public DriveMonitor(DriveMediaSource source, AppSettings settings, TimeSpan? interval = null)
    {
        _source = source;
        _settings = settings;
        Interval = interval ?? DefaultInterval;
        source.Drives.DrivesChanged += (_, _) =>
        {
            Interlocked.Exchange(ref _drivesChanged, 1); // the next poll closes the check transport first
            _ = PollAsync();
        };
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
        try
        {
            _source.ReleaseCheckTransport(); // The caller gets the drive with no handle of the monitor left open on it.
        }
        finally
        {
            _gate.Release();
        }

        return new Resume(this);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        // A poll in flight finishes first (a few commands); the check transport is closed with nothing using it.
        if (_gate.Wait(TimeSpan.FromSeconds(5)))
        {
            try
            {
                _source.ReleaseCheckTransport();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>
    /// One poll: the full medium query (<see cref="QueryAsync"/>) only on the first poll, when the selected drive
    /// changed, when the last reading failed, or when the cheap check (<see cref="DriveMediaSource.Check"/>: TEST UNIT
    /// READY + GET EVENT STATUS NOTIFICATION) reports a media change; otherwise the last snapshot is kept as is.
    /// </summary>
    public async Task<MediaSnapshot?> PollOnceAsync()
    {
        if (IsSuspended) return Last;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsSuspended) return _last;
            if (Interlocked.Exchange(ref _drivesChanged, 0) != 0) _source.ReleaseCheckTransport();
            var last = _last;
            var drive = _source.Select(_settings);
            if (last is not null && drive is not null && last.Drive == drive && last.Media is { } media)
            {
                var check = await Task.Run(() => _source.Check(drive)).ConfigureAwait(false);
                var hadMedium = media.Kind != MediaKind.None;
                if (check is { Changed: false, Present: { } present } && present == hadMedium) return last;
            }

            var read = drive is null ? null : await Task.Run(() => _source.Query(drive)).ConfigureAwait(false);
            return Publish(new MediaSnapshot(drive, read));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PollAsync()
    {
        try
        {
            await PollOnceAsync().ConfigureAwait(false);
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
