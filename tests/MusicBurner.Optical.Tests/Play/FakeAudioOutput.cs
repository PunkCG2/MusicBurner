using MusicBurner.Core.Audio;

namespace MusicBurner.Optical.Tests.Play;

/// <summary>
/// <see cref="IAudioOutput"/> driven by the test: <see cref="Pull"/> calls the fill callback on the test thread and
/// keeps what it received. <see cref="Stop"/> waits for a <see cref="Pull"/> in progress, as a real output does.
/// </summary>
public sealed class FakeAudioOutput : IAudioOutput
{
    private readonly object _lock = new();
    private readonly List<short> _received = [];
    private AudioFill? _fill;
    private bool _running;

    /// <inheritdoc />
    public event EventHandler? DeviceLost;

    /// <summary>Calls of <see cref="Start"/>.</summary>
    public int StartCount
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        private set => field = value;
    }

    /// <summary>Calls of <see cref="Stop"/>.</summary>
    public int StopCount
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        private set => field = value;
    }

    /// <inheritdoc />
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    /// <summary>Everything delivered by the fill callback so far (interleaved samples).</summary>
    public short[] Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>When set, <see cref="Start"/> throws it (no output device), without starting.</summary>
    public Exception? StartFailure
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        set
        {
            lock (_lock)
            {
                field = value;
            }
        }
    }

    /// <inheritdoc />
    public void Start(AudioFill fill)
    {
        lock (_lock)
        {
            if (StartFailure is { } failure)
            {
                throw failure;
            }

            _fill = fill;
            _running = true;
            StartCount++;
            Monitor.PulseAll(_lock);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_lock)
        {
            _running = false;
            StopCount++;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>
    /// Asks the player for <paramref name="frames"/> frames in one callback, if running. Returns false when not running.
    /// </summary>
    public bool Pull(int frames)
    {
        lock (_lock)
        {
            if (!_running || _fill is null)
            {
                return false;
            }

            var buf = new short[frames * 2];
            _fill(buf);
            _received.AddRange(buf);
            return true;
        }
    }

    /// <summary>Waits until <see cref="Start"/> has been called at least <paramref name="count"/> times.</summary>
    public void WaitForStarts(int count, TimeSpan? timeout = null) =>
        WaitUntil(() => StartCount >= count && _running, timeout, $"{count} output start(s)");

    /// <summary>Simulates the device going away: the output stops and <see cref="DeviceLost"/> is raised.</summary>
    public void RaiseDeviceLost()
    {
        lock (_lock)
        {
            _running = false;
        }

        DeviceLost?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private void WaitUntil(Func<bool> condition, TimeSpan? timeout, string what)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        lock (_lock)
        {
            while (!condition())
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_lock, left) && !condition())
                {
                    throw new TimeoutException($"Timed out waiting for {what}.");
                }
            }
        }
    }
}
