using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using MusicBurner.Optical;
using MusicBurner.Platform.Windows.Interop;

namespace MusicBurner.Platform.Windows;

/// <summary>
/// <see cref="IDriveWatcher"/> over IMAPI2 <c>MsftDiscMaster2</c> (spec §9.1). Listens to
/// <c>DDiscMaster2Events.NotifyDeviceAdded/Removed</c>; if the connection point is unavailable it
/// falls back to re-enumerating every 2 s.
/// </summary>
public sealed class ImapiDriveWatcher : IDriveWatcher, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly DriveWorker _worker;
    private readonly object _gate = new();
    private IDiscMaster2? _master;
    private IConnectionPoint? _connectionPoint;
    private int _cookie;
    private Timer? _pollTimer;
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
                var type = Type.GetTypeFromCLSID(Imapi2Clsid.MsftDiscMaster2, throwOnError: true)!;
                _master = (IDiscMaster2)Activator.CreateInstance(type)!;
                _drives = Enumerate(_master);
                SubscribeOrPoll();
            });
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

    /// <summary>True when IMAPI2 events are subscribed; false when polling.</summary>
    public bool UsesEvents => _connectionPoint is not null;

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
        _pollTimer?.Dispose();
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

    /// <summary>Builds <c>"VendorId ProductId (VolumePathNames[0])"</c>.</summary>
    internal static string FormatDisplayName(string? vendorId, string? productId, string? firstVolumePath)
    {
        var name = $"{vendorId?.Trim()} {productId?.Trim()}".Trim();
        return string.IsNullOrEmpty(firstVolumePath) ? name : $"{name} ({firstVolumePath})";
    }

    /// <summary>Called by IMAPI2 on an arbitrary thread; re-enumerates on the worker.</summary>
    internal void OnDeviceChanged() => _worker.Post(Refresh);

    private void SubscribeOrPoll()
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
            _connectionPoint = null;
            _pollTimer = new Timer(_ => OnDeviceChanged(), null, PollInterval, PollInterval);
        }
    }

    private void Refresh()
    {
        if (_disposed || _master is null)
        {
            return;
        }

        IReadOnlyList<DriveId> fresh;
        try
        {
            fresh = Enumerate(_master);
        }
        catch (COMException)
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
            var uniqueId = master.GetItem(i);
            IDiscRecorder2? recorder = null;
            try
            {
                var type = Type.GetTypeFromCLSID(Imapi2Clsid.MsftDiscRecorder2, throwOnError: true)!;
                recorder = (IDiscRecorder2)Activator.CreateInstance(type)!;
                recorder.InitializeDiscRecorder(uniqueId);
                var paths = recorder.GetVolumePathNames();
                var first = paths is { Length: > 0 } ? paths[0] as string : null;
                list.Add(new DriveId(uniqueId, FormatDisplayName(recorder.GetVendorId(), recorder.GetProductId(), first)));
            }
            catch (COMException)
            {
                // Recorder vanished between enumeration and initialization.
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
                owner.OnDeviceChanged();
            }

            return 0;
        }

        public int NotifyDeviceAdded(IntPtr obj, IntPtr uniqueId)
        {
            owner.OnDeviceChanged();
            return 0;
        }

        public int NotifyDeviceRemoved(IntPtr obj, IntPtr uniqueId)
        {
            owner.OnDeviceChanged();
            return 0;
        }
    }
}
