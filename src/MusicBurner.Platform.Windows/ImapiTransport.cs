using System.Globalization;
using System.Runtime.InteropServices;
using MusicBurner.Optical;
using MusicBurner.Platform.Windows.Interop;

namespace MusicBurner.Platform.Windows;

/// <summary>
/// <see cref="IMmcTransport"/> over IMAPI2 <c>IDiscRecorder2Ex.SendCommand*</c> (spec §5, §5.1).
/// Owns a <see cref="DriveWorker"/>; the recorder objects are created from the recorder's unique id on it.
/// </summary>
public sealed class ImapiTransport : IMmcTransport
{
    /// <summary>Upper bound for one transfer, whatever the drive reports (spec §5.1: ≤ 64 KB).</summary>
    public const int TransferCap = 65536;

    private readonly DriveWorker _worker;
    private IDiscRecorder2? _recorder;
    private IDiscRecorder2Ex? _recorderEx;
    private bool _exclusive;
    private bool _disposed;

    /// <summary>Opens the recorder whose IMAPI2 unique id is <paramref name="uniqueId"/>.</summary>
    public ImapiTransport(string uniqueId)
    {
        ArgumentException.ThrowIfNullOrEmpty(uniqueId);
        UniqueId = uniqueId;
        _worker = new DriveWorker("MusicBurner.DriveWorker");
        try
        {
            MaxTransferBytes = _worker.Invoke(() =>
            {
                var type = Type.GetTypeFromCLSID(Imapi2Clsid.MsftDiscRecorder2, throwOnError: true)!;
                var recorder = (IDiscRecorder2)Activator.CreateInstance(type)!;
                _recorder = recorder;
                recorder.InitializeDiscRecorder(uniqueId);
                _recorderEx = (IDiscRecorder2Ex)recorder;
                var hr = _recorderEx.GetMaximumNonPageAlignedTransferSize(out var max);
                if (hr < 0)
                {
                    throw new OpticalException(Format("GetMaximumNonPageAlignedTransferSize failed", hr));
                }

                return ComputeMaxTransfer(max);
            });
        }
        catch (COMException ex)
        {
            DisposeCore();
            throw new OpticalException(Format($"Cannot open recorder {uniqueId}", ex.HResult));
        }
        catch (InvalidCastException ex)
        {
            // QueryInterface for IDiscRecorder2 or IDiscRecorder2Ex failed.
            DisposeCore();
            throw new OpticalException(Format($"Recorder {uniqueId} does not expose IDiscRecorder2/IDiscRecorder2Ex", ex.HResult));
        }
        catch
        {
            DisposeCore();
            throw;
        }
    }

    /// <summary>IMAPI2 unique id of the recorder.</summary>
    public string UniqueId { get; }

    /// <inheritdoc />
    public int MaxTransferBytes { get; }

    /// <summary>Owner reported by IMAPI2 (<c>ExclusiveAccessOwner</c>); empty when nobody holds the drive.</summary>
    internal string? ExclusiveAccessOwner
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _worker.Invoke(() =>
            {
                try
                {
                    return _recorder!.GetExclusiveAccessOwner();
                }
                catch (COMException)
                {
                    return null;
                }
            });
        }
    }

    /// <summary>
    /// True when the last successful <see cref="AcquireExclusive"/> had to retry with <c>force=true</c>
    /// (e.g. Explorer's shell burning held the volume). False after a plain acquire.
    /// </summary>
    public bool LastAcquireForced { get; private set; }

    /// <summary>
    /// Takes exclusive access. A no-op when this transport already holds it (not ref-counted).
    /// Tries <c>force=false</c> first; when that fails with E_FAIL or E_IMAPI_RECORDER_LOCKED and no
    /// application is named as owner (the Windows shell holds the volume without registering a name),
    /// retries once with <c>force=true</c> and sets <see cref="LastAcquireForced"/>.
    /// A named owner is never forced: an <see cref="OpticalException"/> naming it is thrown instead.
    /// </summary>
    public void AcquireExclusive(string appName)
    {
        ArgumentException.ThrowIfNullOrEmpty(appName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_exclusive)
        {
            return;
        }

        var forced = _worker.Invoke(() =>
        {
            int hr;
            try
            {
                _recorder!.AcquireExclusiveAccess(false, appName);
                return false;
            }
            catch (COMException ex)
            {
                hr = ex.HResult;
            }

            string? owner;
            try
            {
                owner = _recorder!.GetExclusiveAccessOwner();
            }
            catch (COMException)
            {
                owner = null;
            }

            if (!ShouldForce(hr, owner))
            {
                var message = string.IsNullOrEmpty(owner)
                    ? "AcquireExclusiveAccess failed"
                    : $"AcquireExclusiveAccess failed: the drive is held by \"{owner}\"";
                throw new OpticalException(Format(message, hr));
            }

            try
            {
                _recorder!.AcquireExclusiveAccess(true, appName);
                return true;
            }
            catch (COMException ex)
            {
                throw new OpticalException(Format("AcquireExclusiveAccess failed (also with force)", ex.HResult));
            }
        });
        _exclusive = true;
        LastAcquireForced = forced;
    }

    /// <summary>E_FAIL: returned when the Windows shell (Explorer burning) holds the volume.</summary>
    internal const int EFail = unchecked((int)0x80004005);

    /// <summary>E_IMAPI_RECORDER_LOCKED (imapi2error.h): the device has been exclusively locked.</summary>
    internal const int ERecorderLocked = unchecked((int)0xC0AA0210);

    /// <summary>
    /// Whether a failed non-forced acquire may be retried with <c>force=true</c>: only for E_FAIL or
    /// E_IMAPI_RECORDER_LOCKED, and only when no application is named as owner (an anonymous hold such as
    /// the shell's). A named owner is another program mid-operation and is never forced.
    /// </summary>
    internal static bool ShouldForce(int hr, string? owner) =>
        (hr == EFail || hr == ERecorderLocked) && string.IsNullOrWhiteSpace(owner);

    /// <summary>Releases exclusive access. Idempotent: a no-op when not held or after <see cref="Dispose"/>.</summary>
    public void ReleaseExclusive()
    {
        if (_disposed || !_exclusive)
        {
            return;
        }

        _worker.Invoke(() =>
        {
            try
            {
                _recorder!.ReleaseExclusiveAccess();
            }
            catch (COMException ex)
            {
                throw new OpticalException(Format("ReleaseExclusiveAccess failed", ex.HResult));
            }
        });
        _exclusive = false;
    }

    /// <inheritdoc />
    public unsafe MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateExecuteArgs(cdb.Length, dataIn.Length, dataOut.Length, MaxTransferBytes);

        var timeoutSeconds = TimeoutSeconds(timeout);
        var cdbLength = (uint)cdb.Length;
        var inLength = (uint)dataIn.Length;
        var outLength = (uint)dataOut.Length;

        fixed (byte* pCdb = cdb)
        fixed (byte* pIn = dataIn)
        fixed (byte* pOut = dataOut)
        {
            // The caller blocks until the worker finishes, so the pinned pointers stay valid.
            var cdbPtr = (IntPtr)pCdb;
            var inPtr = (IntPtr)pIn;
            var outPtr = (IntPtr)pOut;
            var sense = new byte[18];

            var (hr, transferred) = _worker.Invoke(() =>
            {
                fixed (byte* pSense = sense)
                {
                    var ex = _recorderEx!;
                    if (outLength > 0)
                    {
                        var h = ex.SendCommandSendDataToDevice(cdbPtr, cdbLength, (IntPtr)pSense, timeoutSeconds, outPtr, outLength);
                        return (h, SentBytes(h, (int)outLength));
                    }

                    if (inLength > 0)
                    {
                        var h = ex.SendCommandGetDataFromDevice(cdbPtr, cdbLength, (IntPtr)pSense, timeoutSeconds, inPtr, inLength, out var fetched);
                        return (h, (int)Math.Min(fetched, inLength));
                    }

                    return (ex.SendCommandNoData(cdbPtr, cdbLength, (IntPtr)pSense, timeoutSeconds), 0);
                }
            });

            return Interpret(hr, sense, transferred, cdb[0]);
        }
    }

    /// <summary>Releases exclusive access if held and frees the COM objects and the worker thread.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_exclusive)
        {
            try
            {
                _worker.Invoke(() => _recorder?.ReleaseExclusiveAccess());
            }
            catch (COMException)
            {
                // Best effort on teardown.
            }

            _exclusive = false;
        }

        DisposeCore();
    }

    /// <summary>
    /// Bytes sent by a dataOut command: the full buffer for any non-failure HRESULT (S_OK, or a sense-carrying
    /// success code such as a RECOVERED ERROR), 0 on failure. <see cref="Interpret"/> zeroes it when the result is not Ok.
    /// </summary>
    internal static int SentBytes(int hr, int outLength) => hr >= 0 ? outLength : 0;

    /// <summary>Argument checks for <see cref="Execute"/>; data phases above <paramref name="maxTransfer"/> are rejected up front.</summary>
    internal static void ValidateExecuteArgs(int cdbLength, int inLength, int outLength, int maxTransfer)
    {
        if (cdbLength is < 6 or > 16)
        {
            throw new ArgumentException("CDB must be 6 to 16 bytes long.", nameof(cdbLength));
        }

        if (inLength > 0 && outLength > 0)
        {
            throw new ArgumentException("At most one of dataIn/dataOut may be non-empty.", nameof(outLength));
        }

        if (inLength > maxTransfer || outLength > maxTransfer)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Transfer of {Math.Max(inLength, outLength)} bytes exceeds MaxTransferBytes ({maxTransfer})."),
                inLength > maxTransfer ? nameof(inLength) : nameof(outLength));
        }
    }

    /// <summary><c>min(65536, reported)</c>; a zero report falls back to the cap.</summary>
    internal static int ComputeMaxTransfer(uint reported) =>
        reported == 0 ? TransferCap : (int)Math.Min(TransferCap, reported);

    /// <summary>Timeout in whole seconds, rounded up, at least 1.</summary>
    internal static uint TimeoutSeconds(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return 1;
        }

        var seconds = Math.Ceiling(timeout.TotalSeconds);
        return seconds >= uint.MaxValue ? uint.MaxValue : (uint)seconds;
    }

    /// <summary>
    /// Maps an IMAPI2 HRESULT plus the 18-byte sense buffer to an <see cref="MmcResult"/>:
    /// <list type="bullet">
    /// <item>S_OK → Ok, with <paramref name="transferred"/> bytes.</item>
    /// <item>Non-failure HRESULT (e.g. S_IMAPI_COMMAND_HAS_SENSE_DATA) with sense key 1 (RECOVERED ERROR) → Ok, sense reported, bytes kept.</item>
    /// <item>Any other non-S_OK HRESULT with valid sense → Ok=false, 0 bytes.</item>
    /// <item>Any non-S_OK HRESULT without parsable sense → <see cref="OpticalException"/>.</item>
    /// </list>
    /// </summary>
    internal static MmcResult Interpret(int hr, ReadOnlySpan<byte> sense, int transferred, byte opcode)
    {
        if (hr == 0)
        {
            return new MmcResult(true, default, transferred);
        }

        if (!TryParseSense(sense, out var parsed))
        {
            throw new OpticalException(Format($"MMC command {opcode:X2}h failed without sense data", hr));
        }

        if (hr > 0 && parsed.Key == 0x01)
        {
            return new MmcResult(true, parsed, transferred);
        }

        return new MmcResult(false, parsed, 0);
    }

    /// <summary>Parses fixed (70h/71h) or descriptor (72h/73h) sense data.</summary>
    internal static bool TryParseSense(ReadOnlySpan<byte> sense, out MmcSense parsed)
    {
        parsed = default;
        if (sense.Length < 4)
        {
            return false;
        }

        switch (sense[0] & 0x7F)
        {
            case 0x70 or 0x71 when sense.Length >= 14:
                parsed = new MmcSense((byte)(sense[2] & 0x0F), sense[12], sense[13]);
                return parsed != default;
            case 0x72 or 0x73:
                parsed = new MmcSense((byte)(sense[1] & 0x0F), sense[2], sense[3]);
                return parsed != default;
            default:
                return false;
        }
    }

    private static string Format(string message, int hr) =>
        string.Create(CultureInfo.InvariantCulture, $"{message} (HRESULT 0x{hr:X8}).");

    private void DisposeCore()
    {
        try
        {
            _worker.Invoke(() =>
            {
                if (_recorder is not null)
                {
                    Marshal.FinalReleaseComObject(_recorder);
                }

                _recorder = null;
                _recorderEx = null;
            });
        }
        catch (ObjectDisposedException)
        {
        }

        _worker.Dispose();
    }
}
