using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MusicBurner.Audio.Native;
using MusicBurner.Core.Audio;

namespace MusicBurner.Audio.Playback;

/// <summary>
/// <see cref="IAudioOutput"/> on miniaudio through the mbaudio shim (spec §6.4): 44 100 Hz, s16, stereo
/// interleaved, default playback device in shared mode (miniaudio follows default-device changes). Samples are
/// passed through unmodified.
/// </summary>
/// <remarks>
/// The device is opened on the first <see cref="Start"/> and kept open across <see cref="Stop"/>/<see cref="Start"/>.
/// After a device loss it is closed and reopened on the next <see cref="Start"/>, so playback resumes on the current
/// default device. Dispose the instance to release the device: while a device is open, a <see cref="GCHandle"/>
/// keeps it alive for the native callbacks.
/// </remarks>
/// <param name="nullBackend">Use miniaudio's null backend (no sound card; consumes samples in real time). For tests.</param>
public sealed unsafe class MiniaudioOutput(bool nullBackend = false) : IAudioOutput
{
    private readonly Lock _gate = new();
    private GCHandle _self;
    private nint _device;
    private bool _disposed;

    // Read by the native callbacks without locks.
    private AudioFill? _fill;
    private volatile bool _running;
    private volatile bool _lost;

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <inheritdoc />
    public event EventHandler? DeviceLost;

    /// <inheritdoc />
    /// <remarks>Calling it while running only replaces the fill callback.</remarks>
    /// <exception cref="AudioBackendException">mbaudio cannot be loaded, or the device cannot be opened or started.</exception>
    public void Start(AudioFill fill)
    {
        ArgumentNullException.ThrowIfNull(fill);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_lost)
            {
                // The lost device cannot be trusted to restart: reopen on the current default device.
                CloseDevice();
            }

            Volatile.Write(ref _fill, fill);
            if (_running)
            {
                return;
            }

            if (_device == 0)
            {
                OpenDevice();
            }

            var result = MbAudio.mbp_start(_device);
            if (result != 0)
            {
                Volatile.Write(ref _fill, null);
                throw new AudioBackendException($"miniaudio could not start the output device (ma_result {result}).");
            }

            _running = true;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            if (_device != 0)
            {
                // Waits for miniaudio's worker thread: no fill callback is in progress afterwards. The result is
                // ignored: stopping an already stopped device succeeds, and there is nothing else to undo.
                _ = MbAudio.mbp_stop(_device);
            }

            _running = false;
            Volatile.Write(ref _fill, null);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseDevice();
        }
    }

    private void OpenDevice()
    {
        MiniaudioLoader.EnsureLoaded();

        _self = GCHandle.Alloc(this);
        nint device;
        var result = MbAudio.mbp_open(
            nullBackend ? 1 : 0, &OnFill, &OnNotify, (void*)GCHandle.ToIntPtr(_self), &device);
        if (result != 0)
        {
            _self.Free();
            throw new AudioBackendException($"miniaudio could not open the default output device (ma_result {result}).");
        }

        _device = device;
        _lost = false;
    }

    /// <summary>Closes the device (stopping it first); no native callback runs afterwards.</summary>
    private void CloseDevice()
    {
        if (_device != 0)
        {
            MbAudio.mbp_close(_device);
            _device = 0;
            _self.Free();
        }

        _running = false;
        _lost = false;
        Volatile.Write(ref _fill, null);
    }

    /// <summary>miniaudio's real-time thread: no allocation, no locks, no exception may escape.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFill(void* user, short* frames, uint frameCount)
    {
        var buffer = new Span<short>(frames, (int)(frameCount * 2));
        try
        {
            var self = (MiniaudioOutput)GCHandle.FromIntPtr((nint)user).Target!;
            if (Volatile.Read(ref self._fill) is { } fill)
            {
                fill(buffer);
            }
            else
            {
                buffer.Clear();
            }
        }
#pragma warning disable CA1031 // An exception crossing into native code would terminate the process.
        catch
#pragma warning restore CA1031
        {
            buffer.Clear();
        }
    }

    /// <summary>miniaudio's thread (not necessarily the fill thread): raise <see cref="DeviceLost"/> on the ThreadPool.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNotify(void* user, int notification)
    {
        if (notification != MbAudio.EventDeviceLost)
        {
            return;
        }

        try
        {
            var self = (MiniaudioOutput)GCHandle.FromIntPtr((nint)user).Target!;
            self._running = false;
            self._lost = true;
            ThreadPool.UnsafeQueueUserWorkItem(
                static output => output.DeviceLost?.Invoke(output, EventArgs.Empty), self, preferLocal: false);
        }
#pragma warning disable CA1031 // An exception crossing into native code would terminate the process.
        catch
#pragma warning restore CA1031
        {
        }
    }
}
