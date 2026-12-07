using MusicBurner.Optical;

namespace MusicBurner.App.Platform;

/// <summary>
/// Drive watcher that is usable at once and becomes the real one later. The real watcher (IMAPI2) is created on a pool
/// thread, which can take seconds (or hang when the drive is busy, and never returns when created on the STA UI
/// thread); until it arrives the list is empty ("no recorder"). When it arrives it is swapped in and
/// <see cref="DrivesChanged"/> is raised. A watcher that arrives after <see cref="Dispose"/> is disposed at once; a
/// factory failure leaves the list empty.
/// </summary>
public sealed class DeferredDriveWatcher : IDriveWatcher, IDisposable
{
    private readonly Lock _lock = new();
    private IDriveWatcher? _inner;
    private bool _disposed;

    /// <summary>Starts creating the real watcher with <paramref name="factory"/> on a pool thread.</summary>
    public DeferredDriveWatcher(Func<IDriveWatcher> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Ready = Task.Run(() => Attach(factory));
    }

    /// <summary>Completes when the real watcher was attached, discarded or failed.</summary>
    public Task Ready { get; }

    /// <summary>The real watcher, once attached.</summary>
    public IDriveWatcher? Inner
    {
        get
        {
            lock (_lock) return _inner;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DriveId> Drives => Inner?.Drives ?? [];

    /// <inheritdoc />
    public event EventHandler? DrivesChanged;

    /// <inheritdoc />
    public IMmcTransport Open(DriveId id) =>
        Inner is { } w ? w.Open(id) : throw new OpticalException($"Drive not available yet: {id.DisplayName}");

    /// <inheritdoc />
    public void Dispose()
    {
        IDriveWatcher? inner;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            inner = _inner;
            _inner = null;
        }

        if (inner is not null) inner.DrivesChanged -= OnInnerChanged;
        (inner as IDisposable)?.Dispose();
    }

    private void Attach(Func<IDriveWatcher> factory)
    {
        IDriveWatcher created;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        System.Diagnostics.Trace.TraceInformation("Drive watcher: creating.");
        try
        {
            created = factory();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError($"Drive watcher unavailable: {ex.Message}");
            return;
        }

        bool attached;
        lock (_lock)
        {
            attached = !_disposed;
            if (attached)
            {
                _inner = created;
                created.DrivesChanged += OnInnerChanged;
            }
        }

        if (!attached)
        {
            // Arrived after the app shut down.
            (created as IDisposable)?.Dispose();
            return;
        }

        System.Diagnostics.Trace.TraceInformation(
            $"Drive watcher: attached after {clock.ElapsedMilliseconds} ms with {created.Drives.Count} drive(s): {string.Join(", ", created.Drives.Select(d => d.DisplayName))}.");
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnInnerChanged(object? sender, EventArgs e)
    {
        var drives = Drives;
        System.Diagnostics.Trace.TraceInformation(
            $"Drive watcher: drives changed, {drives.Count} drive(s): {string.Join(", ", drives.Select(d => d.DisplayName))}.");
        DrivesChanged?.Invoke(this, e);
    }
}
