using System.Runtime.InteropServices;

namespace MusicBurner.Platform.Windows.Interop;

// Hand-written classic COM interop for IMAPI2 (imapi2.h, Windows SDK 10.0.26100.0).
// Vtable order matters: every method of each interface is declared, in header order.

internal static class Imapi2Clsid
{
    public static readonly Guid MsftDiscMaster2 = new("2735412E-7F64-5B0F-8F00-5D77AFBE261E");
    public static readonly Guid MsftDiscRecorder2 = new("2735412D-7F64-5B0F-8F00-5D77AFBE261E");
}

internal static class Imapi2HResult
{
    /// <summary>S_IMAPI_COMMAND_HAS_SENSE_DATA (imapi2error.h): success code, the sense buffer is valid.</summary>
    public const int CommandHasSenseData = 0x00AA0200;
}

/// <summary>IDiscMaster2 (dual, derives from IDispatch). Only the vtable is used; property getters are methods.</summary>
[ComImport]
[Guid("27354130-7F64-5B0F-8F00-5D77AFBE261E")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IDiscMaster2
{
    [return: MarshalAs(UnmanagedType.Interface)]
    object GetNewEnum();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetItem(int index);

    int GetCount();

    [return: MarshalAs(UnmanagedType.VariantBool)]
    bool GetIsSupportedEnvironment();
}

/// <summary>DDiscMaster2Events DISPIDs (imapi2.h).</summary>
internal static class DDiscMaster2EventsDispId
{
    public const int DeviceAdded = 0x100;
    public const int DeviceRemoved = 0x101;
}

/// <summary>
/// DDiscMaster2Events sink, declared as IUnknown-based with the IDispatch slots spelled out, so the
/// managed sink controls <c>Invoke</c> and the direct vtable methods with no type library.
/// </summary>
[ComImport]
[Guid("27354131-7F64-5B0F-8F00-5D77AFBE261E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDDiscMaster2EventsSink
{
    [PreserveSig]
    int GetTypeInfoCount(out uint count);

    [PreserveSig]
    int GetTypeInfo(uint index, int lcid, out IntPtr typeInfo);

    [PreserveSig]
    int GetIDsOfNames(ref Guid riid, IntPtr names, uint count, int lcid, IntPtr dispIds);

    [PreserveSig]
    int Invoke(int dispId, ref Guid riid, int lcid, ushort flags, IntPtr dispParams, IntPtr varResult, IntPtr excepInfo, IntPtr argErr);

    [PreserveSig]
    int NotifyDeviceAdded(IntPtr obj, IntPtr uniqueId);

    [PreserveSig]
    int NotifyDeviceRemoved(IntPtr obj, IntPtr uniqueId);
}

/// <summary>IDiscRecorder2 (dual, derives from IDispatch).</summary>
[ComImport]
[Guid("27354133-7F64-5B0F-8F00-5D77AFBE261E")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IDiscRecorder2
{
    void EjectMedia();

    void CloseTray();

    void AcquireExclusiveAccess([MarshalAs(UnmanagedType.VariantBool)] bool force, [MarshalAs(UnmanagedType.BStr)] string clientName);

    void ReleaseExclusiveAccess();

    void DisableMcn();

    void EnableMcn();

    void InitializeDiscRecorder([MarshalAs(UnmanagedType.BStr)] string recorderUniqueId);

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetActiveDiscRecorder();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetVendorId();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetProductId();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetProductRevision();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetVolumeName();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetVolumePathNames();

    [return: MarshalAs(UnmanagedType.VariantBool)]
    bool GetDeviceCanLoadMedia();

    int GetLegacyDeviceNumber();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetSupportedFeaturePages();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetCurrentFeaturePages();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetSupportedProfiles();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetCurrentProfiles();

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)]
    object[] GetSupportedModePages();

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetExclusiveAccessOwner();
}

/// <summary>
/// IDiscRecorder2Ex (IUnknown-based). Buffers are raw pointers: callers pin them for the call.
/// Methods returning <c>BYTE**</c> hand back CoTaskMem blocks the caller must free.
/// </summary>
[ComImport]
[Guid("27354132-7F64-5B0F-8F00-5D77AFBE261E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDiscRecorder2Ex
{
    [PreserveSig]
    int SendCommandNoData(IntPtr cdb, uint cdbSize, IntPtr senseBuffer18, uint timeoutSeconds);

    [PreserveSig]
    int SendCommandSendDataToDevice(IntPtr cdb, uint cdbSize, IntPtr senseBuffer18, uint timeoutSeconds, IntPtr buffer, uint bufferSize);

    [PreserveSig]
    int SendCommandGetDataFromDevice(IntPtr cdb, uint cdbSize, IntPtr senseBuffer18, uint timeoutSeconds, IntPtr buffer, uint bufferSize, out uint bufferFetched);

    [PreserveSig]
    int ReadDvdStructure(uint format, uint address, uint layer, uint agid, out IntPtr data, out uint count);

    [PreserveSig]
    int SendDvdStructure(uint format, IntPtr data, uint count);

    [PreserveSig]
    int GetAdapterDescriptor(out IntPtr data, out uint byteSize);

    [PreserveSig]
    int GetDeviceDescriptor(out IntPtr data, out uint byteSize);

    [PreserveSig]
    int GetDiscInformation(out IntPtr discInformation, out uint byteSize);

    [PreserveSig]
    int GetTrackInformation(uint address, int addressType, out IntPtr trackInformation, out uint byteSize);

    [PreserveSig]
    int GetFeaturePage(int requestedFeature, [MarshalAs(UnmanagedType.U1)] bool currentFeatureOnly, out IntPtr featureData, out uint byteSize);

    [PreserveSig]
    int GetModePage(int requestedModePage, int requestType, out IntPtr modePageData, out uint byteSize);

    [PreserveSig]
    int SetModePage(int requestType, IntPtr data, uint byteSize);

    [PreserveSig]
    int GetSupportedFeaturePages([MarshalAs(UnmanagedType.U1)] bool currentFeatureOnly, out IntPtr featureData, out uint byteSize);

    [PreserveSig]
    int GetSupportedProfiles([MarshalAs(UnmanagedType.U1)] bool currentOnly, out IntPtr profileTypes, out uint validProfiles);

    [PreserveSig]
    int GetSupportedModePages(int requestType, out IntPtr modePageTypes, out uint validPages);

    [PreserveSig]
    int GetByteAlignmentMask(out uint value);

    [PreserveSig]
    int GetMaximumNonPageAlignedTransferSize(out uint value);

    [PreserveSig]
    int GetMaximumPageAlignedTransferSize(out uint value);
}
