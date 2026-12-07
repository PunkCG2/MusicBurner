using System.Runtime.InteropServices;

namespace MusicBurner.Platform.Windows;

/// <summary>
/// Windows device notification for CD/DVD drives (<c>CM_Register_Notification</c> on
/// <c>GUID_DEVINTERFACE_CDROM</c>): calls <c>onChange</c> (true = arrival) on a system thread pool thread when a
/// drive interface arrives or is removed. No window and no polling. <see cref="PresentInterfaces"/> reads the same
/// list Windows notifies about. Replaces the IMAPI2 <c>DDiscMaster2Events</c>, which subscribe
/// without error but never fire on the GU90N (USB, measured 2026-12-07).
/// </summary>
internal sealed partial class CdromArrivalNotifier : IDisposable
{
    /// <summary><c>GUID_DEVINTERFACE_CDROM</c>.</summary>
    public static readonly Guid CdromInterfaceClass = new("53F56308-B6BF-11D0-94F2-00A0C91EFB8B");

    // sizeof(CM_NOTIFY_FILTER): 4 DWORDs + union of WCHAR[MAX_DEVICE_ID_LEN = 200].
    private const int FilterSize = 16 + (200 * 2);
    private const int ActionInterfaceArrival = 0;
    private const int ActionInterfaceRemoval = 1;
    private const int CrSuccess = 0;
    private const int CrBufferSmall = 0x1A;

    private readonly Action<bool> _onChange;
    private GCHandle _self;
    private IntPtr _handle;
    private int _disposed;

    /// <summary>Registers; throws <see cref="InvalidOperationException"/> when Windows refuses.</summary>
    public unsafe CdromArrivalNotifier(Action<bool> onChange)
    {
        ArgumentNullException.ThrowIfNull(onChange);
        _onChange = onChange;
        _self = GCHandle.Alloc(this);
        var filter = BuildFilter(CdromInterfaceClass);
        fixed (byte* f = filter)
        {
            var cr = CM_Register_Notification(f, GCHandle.ToIntPtr(_self), &Callback, out _handle);
            if (cr != CrSuccess)
            {
                _self.Free();
                throw new InvalidOperationException($"CM_Register_Notification failed (CONFIGRET 0x{cr:X}).");
            }
        }
    }

    /// <summary>
    /// The present CD/DVD drive interfaces (<c>CM_Get_Device_Interface_List</c>); their paths are the IMAPI2 unique
    /// IDs (case aside). Null when Windows refuses.
    /// </summary>
    public static unsafe IReadOnlyList<string>? PresentInterfaces()
    {
        var cls = CdromInterfaceClass;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out var length, ref cls, IntPtr.Zero, 0) != CrSuccess)
            {
                return null;
            }

            var buffer = new char[Math.Max(length, 1)];
            int cr;
            fixed (char* b = buffer)
            {
                cr = CM_Get_Device_Interface_ListW(ref cls, IntPtr.Zero, b, buffer.Length, 0);
            }

            if (cr == CrSuccess)
            {
                return ParseMultiSz(buffer);
            }

            if (cr != CrBufferSmall)
            {
                return null; // CR_BUFFER_SMALL: a drive came between the two calls; read again.
            }
        }

        return null;
    }

    /// <summary>Splits a REG_MULTI_SZ style list (strings ended by NUL, the list by an empty string).</summary>
    internal static IReadOnlyList<string> ParseMultiSz(ReadOnlySpan<char> buffer)
    {
        var list = new List<string>();
        while (buffer.Length > 0 && buffer[0] != '\0')
        {
            var end = buffer.IndexOf('\0');
            if (end < 0)
            {
                end = buffer.Length;
            }

            list.Add(buffer[..end].ToString());
            buffer = end < buffer.Length ? buffer[(end + 1)..] : [];
        }

        return list;
    }

    /// <summary>Builds the <c>CM_NOTIFY_FILTER</c> for device interfaces of <paramref name="interfaceClass"/>.</summary>
    internal static byte[] BuildFilter(Guid interfaceClass)
    {
        var f = new byte[FilterSize];
        BitConverter.TryWriteBytes(f.AsSpan(0, 4), FilterSize); // cbSize
        // Flags 0, FilterType 0 (CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE), Reserved 0: already zero.
        interfaceClass.TryWriteBytes(f.AsSpan(16, 16));
        return f;
    }

    /// <summary>Unregisters; waits for a running callback to return. Never call it from the callback.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _ = CM_Unregister_Notification(_handle);
        _self.Free();
    }

    [UnmanagedCallersOnly]
    private static int Callback(IntPtr notify, IntPtr context, int action, IntPtr eventData, int eventDataSize)
    {
        if (action is ActionInterfaceArrival or ActionInterfaceRemoval
            && GCHandle.FromIntPtr(context).Target is CdromArrivalNotifier { _disposed: 0 } self)
        {
            try
            {
                self._onChange(action == ActionInterfaceArrival);
            }
#pragma warning disable CA1031 // An exception must not cross the native callback boundary.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return 0; // ERROR_SUCCESS
    }

    [LibraryImport("cfgmgr32.dll")]
    private static unsafe partial int CM_Register_Notification(
        byte* filter, IntPtr context, delegate* unmanaged<IntPtr, IntPtr, int, IntPtr, int, int> callback, out IntPtr handle);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Unregister_Notification(IntPtr handle);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid interfaceClass, IntPtr deviceId, int flags);

    [LibraryImport("cfgmgr32.dll")]
    private static unsafe partial int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, IntPtr deviceId, char* buffer, int length, int flags);
}
