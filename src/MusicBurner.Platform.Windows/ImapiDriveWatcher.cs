using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using MusicBurner.Optical;
using MusicBurner.Platform.Windows.Interop;

namespace MusicBurner.Platform.Windows;

/// <summary>
/// <see cref="IDriveWatcher"/> over IMAPI2 <c>MsftDiscMaster2</c> (spec §9.1). Drive arrival and removal come from
/// Windows' device notification (<see cref="CdromArrivalNotifier"/>): the IMAPI2 <c>DDiscMaster2Events</c> subscribe
/// without error but never fire on the GU90N (USB, measured 2026-12-07); they stay subscribed for drives where they
/// do. Each notice re-enumerates a fresh <c>MsftDiscMaster2</c>, then again every second until it lists the drives
/// Windows lists (<see cref="CdromArrivalNotifier.PresentInterfaces"/>; the IMAPI2 unique IDs are those interface
/// paths) and every drive has its drive letter, for at most 15 s: IMAPI2 or the letter may lag the notice. Only when
/// the device notification cannot be registered does the watcher poll the unique IDs every 3 s instead. Every
/// re-read releases its COM objects at once, and at most one notice job and one poll are queued on the worker at a
/// time, so neither memory nor the queue grows however long the app runs. Notices and how each settle ended go to
/// <see cref="Trace"/> (the app's <c>--diag</c> log).
/// </summary>
public sealed class ImapiDriveWatcher : IDriveWatcher, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SettleInterval = TimeSpan.FromSeconds(1);
    private const int MaxSettleReads = 15;

    private readonly DriveWorker _worker;
    private readonly object _gate = new();
    private IDiscMaster2? _master;
    private IConnectionPoint? _connectionPoint;
    private int _cookie;
    private Timer? _pollTimer;
    private CdromArrivalNotifier? _notifier;
    private Timer? _settleTimer;
    private int _settleReads;
    private int _noticeQueued;
    private int _pollQueued;
    private IReadOnlyList<DriveId> _drives = [];
    private bool _disposed;

    /// <summary>Enumerates the drives and subscribes to arrival/removal events.</summary>
    public ImapiDriveWatcher()
    {
        _worker = new DriveWorker("MusicBurner.DriveWatcher");
        try
        {
            _worker.Invoke(() =>
            {
                _master = CreateMaster();
                _drives = Enumerate(_master);
                Subscribe();
            });
            _settleTimer = new Timer(_ => _worker.Post(OnSettleTick), null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                _notifier = new CdromArrivalNotifier(arrival => OnDeviceChanged(arrival ? "Windows arrival" : "Windows removal"));
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                Trace.TraceWarning($"Drive watcher: device notification unavailable ({ex.Message}); polling every {PollInterval.TotalSeconds:0} s.");
                _pollTimer = new Timer(_ => OnPollTick(), null, PollInterval, PollInterval);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DriveId> Drives
    {
        get
        {
            lock (_gate)
            {
                return _drives;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler? DrivesChanged;

    /// <summary>True when IMAPI2 events are subscribed.</summary>
    public bool UsesEvents => _connectionPoint is not null;

    /// <summary>True when Windows' device notification is registered; false when polling.</summary>
    public bool UsesDeviceNotification => _notifier is not null;

    /// <inheritdoc />
    public IMmcTransport Open(DriveId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return new ImapiTransport(id.Id);
    }

    /// <summary>Unsubscribes and frees the COM objects and the worker thread.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifier?.Dispose(); // Waits for a running callback, which only posts to the worker.
        _pollTimer?.Dispose();
        _settleTimer?.Dispose();
        try
        {
            _worker.Invoke(() =>
            {
                if (_connectionPoint is not null)
                {
                    try
                    {
                        _connectionPoint.Unadvise(_cookie);
                    }
                    catch (COMException)
                    {
                    }

                    Marshal.ReleaseComObject(_connectionPoint);
                    _connectionPoint = null;
                }

                if (_master is not null)
                {
                    Marshal.FinalReleaseComObject(_master);
                    _master = null;
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }

        _worker.Dispose();
    }

    /// <summary>
    /// Builds <c>"VendorId ProductId (VolumePathNames[0])"</c>; falls back to <paramref name="uniqueId"/>
    /// when neither vendor nor product could be read.
    /// </summary>
    internal static string FormatDisplayName(string? vendorId, string? productId, string? firstVolumePath, string uniqueId)
    {
        var name = $"{vendorId?.Trim()} {productId?.Trim()}".Trim();
        if (name.Length == 0)
        {
            name = uniqueId;
        }

        return string.IsNullOrEmpty(firstVolumePath) ? name : $"{name} ({firstVolumePath})";
    }

    /// <summary>True when <paramref name="drives"/> holds exactly the drives of <paramref name="ids"/>, in any order.</summary>
    internal static bool SameIds(IReadOnlyList<DriveId> drives, IReadOnlyList<string> ids) =>
        drives.Count == ids.Count && drives.Select(d => d.Id).Order(StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(ids.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    /// <summary>True when a drive has no drive letter yet (no <c>" (X:\)"</c> in its display name).</summary>
    internal static bool LacksLetter(IReadOnlyList<DriveId> drives) =>
        drives.Any(d => !d.DisplayName.EndsWith(":\\)", StringComparison.Ordinal));

    /// <summary>
    /// True when the IMAPI2 list <paramref name="now"/> matches the drives Windows lists (<paramref name="present"/>;
    /// null when unreadable, then only the letters count) and every drive has its letter.
    /// </summary>
    internal static bool Settled(IReadOnlyList<DriveId> now, IReadOnlyList<string>? present) =>
        (present is null || SameIds(now, present)) && !LacksLetter(now);

    /// <summary>
    /// Called by Windows or IMAPI2 on an arbitrary thread; re-enumerates on the worker. A burst of notices queues one
    /// job: the flag is cleared when the job starts, so a notice after that start queues the next one and none is lost.
    /// </summary>
    internal void OnDeviceChanged(string source)
    {
        Trace.TraceInformation($"Drive watcher: {source} notice.");
        if (Interlocked.Exchange(ref _noticeQueued, 1) != 0)
        {
            return;
        }

        _worker.Post(() =>
        {
            Volatile.Write(ref _noticeQueued, 0);
            _settleReads = 0;
            Refresh();
            SettleIfNeeded();
        });
    }

    // Timer thread, fallback only: queues one poll at most; a tick while one is queued or running is skipped, so a
    // worker held up for longer than the interval never piles up jobs.
    private void OnPollTick()
    {
        if (Interlocked.Exchange(ref _pollQueued, 1) != 0)
        {
            return;
        }

        _worker.Post(() =>
        {
            try
            {
                Poll();
            }
            finally
            {
                Volatile.Write(ref _pollQueued, 0);
            }
        });
    }

    // Worker thread.
    private void OnSettleTick()
    {
        Refresh();
        SettleIfNeeded();
    }

    // Worker thread: one more re-read in a second until the list settled, at most MaxSettleReads times.
    private void SettleIfNeeded()
    {
        if (_disposed)
        {
            return;
        }

        var drives = Drives;
        var present = CdromArrivalNotifier.PresentInterfaces();
        if (Settled(drives, present))
        {
            if (_settleReads > 0)
            {
                Trace.TraceInformation($"Drive watcher: settled after {_settleReads} more read(s).");
            }

            _settleReads = 0;
            return;
        }

        if (_settleReads >= MaxSettleReads)
        {
            Trace.TraceWarning(
                $"Drive watcher: not settled after {MaxSettleReads} reads; IMAPI2 [{string.Join(", ", drives.Select(d => d.DisplayName))}], Windows [{(present is null ? "unreadable" : string.Join(", ", present))}].");
            _settleReads = 0;
            return;
        }

        _settleReads++;
        try
        {
            _settleTimer?.Change(SettleInterval, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static IDiscMaster2 CreateMaster()
    {
        var type = Type.GetTypeFromCLSID(Imapi2Clsid.MsftDiscMaster2, throwOnError: true)!;
        return (IDiscMaster2)Activator.CreateInstance(type)!;
    }

    private void Subscribe()
    {
        try
        {
            var container = (IConnectionPointContainer)_master!;
            var iid = typeof(IDDiscMaster2EventsSink).GUID;
            container.FindConnectionPoint(ref iid, out var cp);
            if (cp is null)
            {
                throw new COMException("DDiscMaster2Events connection point not found.");
            }

            cp.Advise(new DiscMaster2EventsSink(this), out _cookie);
            _connectionPoint = cp;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            _connectionPoint = null; // The device notification (or the poll) keeps the list current.
        }
    }

    // Worker thread, fallback only: cheap check of the unique IDs; full re-enumeration when they changed.
    private void Poll()
    {
        if (_disposed)
        {
            return;
        }

        List<string> ids;
        try
        {
            var master = CreateMaster();
            try
            {
                ids = [];
                var count = master.GetCount();
                for (var i = 0; i < count; i++)
                {
                    ids.Add(master.GetItem(i));
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(master);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return; // Device list changing under us: the next tick retries.
        }

        // A drive just plugged in may get its drive letter after the first enumeration: keep refreshing until it has one.
        var drives = Drives;
        if (!SameIds(drives, ids) || LacksLetter(drives))
        {
            Refresh();
        }
    }

    // Worker thread. Enumerates a fresh MsftDiscMaster2: the subscribed one may not see devices that came later.
    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<DriveId> fresh;
        try
        {
            var master = CreateMaster();
            try
            {
                fresh = Enumerate(master);
            }
            finally
            {
                Marshal.FinalReleaseComObject(master);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            changed = !fresh.SequenceEqual(_drives);
            if (changed)
            {
                _drives = fresh;
            }
        }

        if (changed)
        {
            DrivesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static List<DriveId> Enumerate(IDiscMaster2 master)
    {
        var list = new List<DriveId>();
        var count = master.GetCount();
        for (var i = 0; i < count; i++)
        {
            string uniqueId;
            try
            {
                uniqueId = master.GetItem(i);
            }
            catch (COMException)
            {
                continue; // Index vanished while enumerating.
            }

            IDiscRecorder2? recorder = null;
            try
            {
                // Each lookup is independent: a failing property only degrades the display name.
                recorder = TryGet(() =>
                {
                    var type = Type.GetTypeFromCLSID(Imapi2Clsid.MsftDiscRecorder2, throwOnError: true)!;
                    var r = (IDiscRecorder2)Activator.CreateInstance(type)!;
                    try
                    {
                        r.InitializeDiscRecorder(uniqueId);
                        return r;
                    }
                    catch
                    {
                        Marshal.FinalReleaseComObject(r);
                        throw;
                    }
                });
                var vendor = recorder is null ? null : TryGet(recorder.GetVendorId);
                var product = recorder is null ? null : TryGet(recorder.GetProductId);
                var first = recorder is null ? null : TryGet(() =>
                {
                    var paths = recorder.GetVolumePathNames();
                    return paths is { Length: > 0 } ? paths[0] as string : null;
                });
                list.Add(new DriveId(uniqueId, FormatDisplayName(vendor, product, first, uniqueId)));
            }
            finally
            {
                if (recorder is not null)
                {
                    Marshal.FinalReleaseComObject(recorder);
                }
            }
        }

        return list;
    }

    private static T? TryGet<T>(Func<T?> lookup)
        where T : class
    {
        try
        {
            return lookup();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or SafeArrayTypeMismatchException)
        {
            return null;
        }
    }

    /// <summary>COM sink for DDiscMaster2Events; handles both IDispatch::Invoke and direct vtable calls.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class DiscMaster2EventsSink(ImapiDriveWatcher owner) : IDDiscMaster2EventsSink
    {
        private const int EImpl = unchecked((int)0x80004001);
        private const int DispEUnknownName = unchecked((int)0x80020006);

        public int GetTypeInfoCount(out uint count)
        {
            count = 0;
            return 0;
        }

        public int GetTypeInfo(uint index, int lcid, out IntPtr typeInfo)
        {
            typeInfo = IntPtr.Zero;
            return EImpl;
        }

        public int GetIDsOfNames(ref Guid riid, IntPtr names, uint count, int lcid, IntPtr dispIds) => DispEUnknownName;

        public int Invoke(int dispId, ref Guid riid, int lcid, ushort flags, IntPtr dispParams, IntPtr varResult, IntPtr excepInfo, IntPtr argErr)
        {
            if (dispId is DDiscMaster2EventsDispId.DeviceAdded or DDiscMaster2EventsDispId.DeviceRemoved)
            {
                owner.OnDeviceChanged("IMAPI2");
            }

            return 0;
        }

        public int NotifyDeviceAdded(IntPtr obj, IntPtr uniqueId)
        {
            owner.OnDeviceChanged("IMAPI2");
            return 0;
        }

        public int NotifyDeviceRemoved(IntPtr obj, IntPtr uniqueId)
        {
            owner.OnDeviceChanged("IMAPI2");
            return 0;
        }
    }
}
