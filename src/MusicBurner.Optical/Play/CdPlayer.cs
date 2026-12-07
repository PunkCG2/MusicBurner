using System.Threading.Channels;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Read;

namespace MusicBurner.Optical.Play;

/// <summary>
/// CD player engine (design §5.2, §6.2, §6.5). Three threads meet here:
/// <list type="bullet">
/// <item>The <b>reader thread</b> (long-running task) is the only one that touches the drive. It takes the commands of
/// the public methods from a channel, reads the current <see cref="PlaybackPlan"/> with <see cref="CdAudioReader"/>
/// into a <see cref="PcmRing"/>, starts and stops the output, reads the CD-Text (only while stopped or paused: READ TOC
/// format 5 takes seconds and would starve the ring), and raises most events.</item>
/// <item>The <b>audio callback</b> (<see cref="Fill"/>) only copies from the ring. When the ring runs dry it fills the
/// rest with silence, records whether a READ CD was in progress, and signals; it never blocks, allocates or raises
/// events.</item>
/// <item>A <b>thread-pool wait</b> on that signal stops the output and raises <see cref="PlayerAlert.SlowRead"/> or
/// <see cref="PlayerAlert.Underrun"/> even while the reader thread is stuck in a slow READ CD. The reader restarts the
/// output once <see cref="CdPlayerOptions.RefillFrames"/> are buffered again.</item>
/// </list>
/// The output is started and stopped only under <c>_outputLock</c>. Positions come from
/// <see cref="PcmRing.TotalReadFrames"/> through a <see cref="PlayerPositionMap"/>, so they follow what is heard.
/// </summary>
public sealed partial class CdPlayer : ICdPlayer
{
    private const int AudioBytes = CdAudioReader.AudioBytes;
    private const int FramesPerSector = PlayerPositionMap.FramesPerSector;
    private const int SectorsPerSecond = 75;
    private const int MaxSpeed = 0xFFFF;
    private const int MaxNoSense = 3;
    private const int TocAttempts = 3;
    private const int CdTextReads = 3;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    // Safety net only: the reader is woken by commands and by the audio callback.
    private static readonly TimeSpan IdleWait = TimeSpan.FromMilliseconds(250);

    // A second output loss this soon after restarting the output for the first one pauses with NoOutput.
    private static readonly TimeSpan OutputLossWindow = TimeSpan.FromSeconds(5);

    private static readonly IReadOnlyDictionary<(CdTextField, int), string> NoCdText =
        new Dictionary<(CdTextField, int), string>();

    private readonly Func<IMmcTransport> _open;
    private readonly IAudioOutput _output;
    private readonly TimeProvider _time;
    private readonly Channel<Command> _commands =
        Channel.CreateUnbounded<Command>(new UnboundedChannelOptions { SingleReader = true });
    private readonly AutoResetEvent _wake = new(false);
    private readonly AutoResetEvent _starveSignal = new(false);
    private readonly RegisteredWaitHandle _starveWait;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _outputLock = new();
    private readonly AudioFill _fill;
    private readonly PlayerPositionMap _map = new();
    private readonly Task _worker;

    private volatile CdPlayerOptions _options;
    private volatile PcmRing _ring;
    private volatile PlayerState _state = PlayerState.NoDisc;
    private volatile DiscToc? _toc;
    private volatile IReadOnlyDictionary<(CdTextField, int), string> _cdText = NoCdText;
    private volatile PlayMode _mode = PlayMode.Normal;
    private volatile int _selectedTrack;
    private volatile int _chunkFrames = FramesPerSector;
    private volatile bool _disposed;
    private volatile bool _cdTextPending;
    private long _readStarted;       // timestamp of the READ CD in progress (Volatile)
    private long _slowReadElapsed;   // ticks (Volatile)

    // Flags shared with the audio callback (0/1; _starved: 1 = underrun, 2 = slow read).
    private int _endOfData;
    private int _drained;
    private int _starved;
    private int _readInFlight;
    private int _waitingForSpace;

    private bool _outputRunning; // under _outputLock
    private int _outputHolds;    // under _outputLock: posted Pause/Stop/Unload/Eject not handled yet; no restart meanwhile

    // Token source of the READ CD in progress; any posted command cancels it.
    private CancellationTokenSource? _readCts;

    // Reader thread only.
    private IMmcTransport? _transport;
    private MmcDevice? _dev;
    private CdAudioReader? _reader;
    private byte[] _audio = [];
    private bool[] _unreadable = [];
    private int _chunkSectors = 1;
    private int _startFrames = 1;
    private IReadOnlyList<TocTrack> _audioTracks = [];
    private PlaybackPlan? _plan;
    private int _segment;
    private long _readLba;
    private long _nextMapLba;
    private long _writtenFrames;
    private bool _speedSet;
    private CdTextPackMerger? _cdTextMerger;
    private int _cdTextReadsDone;
    private long _lastCommand;       // timestamp of the last command handled
    private long _lastOutputLoss;    // timestamp of the last output loss answered with a restart; 0 = none

    /// <summary>Creates the player and starts its reader thread; nothing is sent to the drive before <see cref="LoadAsync"/>.</summary>
    /// <param name="open">Opens a (non-exclusive) transport to the drive; called on the reader thread.</param>
    /// <param name="output">Audio output; the player starts and stops it but does not dispose it.</param>
    /// <param name="options">Settings.</param>
    /// <param name="time">Clock for the read stall guard.</param>
    public CdPlayer(Func<IMmcTransport> open, IAudioOutput output, CdPlayerOptions options, TimeProvider? time = null)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? TimeProvider.System;
        _ring = new PcmRing(BufferFrames(options));
        _fill = Fill;
        _output.DeviceLost += OnDeviceLost;
        _starveWait = ThreadPool.RegisterWaitForSingleObject(_starveSignal, (_, _) => OnStarved(), null,
                                                             Timeout.Infinite, executeOnlyOnce: false);
        _worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning,
                                        TaskScheduler.Default);
    }

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
    public event EventHandler? CdTextLoaded;

    /// <inheritdoc />
    public event EventHandler<PlayerAlert>? Alert;

    private enum CommandKind
    {
        Load, Unload, Eject, Flush, Shutdown, DeviceLost,
        Play, Pause, Stop, PlayTrack, Next, Previous, Skip, SeekTo, StartScan,
    }

    /// <inheritdoc />
    public PlayerState State => _state;

    /// <inheritdoc />
    public DiscToc? Toc => _toc;

    /// <inheritdoc />
    public IReadOnlyDictionary<(CdTextField, int), string> CdText => _cdText;

    /// <inheritdoc />
    public PlayMode Mode => _mode;

    /// <inheritdoc />
    public bool CdTextPending => _cdTextPending;

    /// <inheritdoc />
    public TimeSpan SlowReadElapsed => TimeSpan.FromTicks(Volatile.Read(ref _slowReadElapsed));

    /// <summary>
    /// Time without commands, while stopped or paused, before the CD-Text is read. It counts from the end of the last
    /// command handled (a Load can take seconds), so a command posted right after another one completes, such as the
    /// Play of "Listen now?" right after loading, comes before the CD-Text read.
    /// </summary>
    internal static TimeSpan CdTextIdleGrace { get; } = TimeSpan.FromMilliseconds(500);

    /// <inheritdoc />
    public int SelectedTrack =>
        _state is PlayerState.Playing or PlayerState.Paused && Position is { Track: > 0 } p ? p.Track : _selectedTrack;

    /// <inheritdoc />
    public PlayerPosition? Position
    {
        get
        {
            if (_toc is not { } toc || _state is PlayerState.NoDisc or PlayerState.NotAudio or PlayerState.Loading)
            {
                return null;
            }

            var lba = _map.LbaHeard(_ring.TotalReadFrames);
            var (track, inTrack, length) = PlaybackPlan.Locate(toc, lba);
            return new PlayerPosition(track, inTrack, length, lba);
        }
    }

    /// <inheritdoc />
    public CdPlayerOptions Options
    {
        get => _options;
        set => _options = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Test hook: called on the reader thread before each READ CD with its first LBA.</summary>
    internal Action<long>? BeforeRead { get; set; }

    /// <inheritdoc />
    public Task LoadAsync(CancellationToken ct) => Request(CommandKind.Load, ct);

    /// <inheritdoc />
    public Task UnloadAsync() => Request(CommandKind.Unload, CancellationToken.None, holdsOutput: true);

    /// <inheritdoc />
    public Task EjectAsync() => Request(CommandKind.Eject, CancellationToken.None, holdsOutput: true);

    /// <summary>Completes once the reader thread has handled every command posted before.</summary>
    internal Task FlushAsync() => Request(CommandKind.Flush, CancellationToken.None);

    /// <inheritdoc />
    public void Play() => Post(new Command(CommandKind.Play));

    /// <inheritdoc />
    public void Pause() => Post(new Command(CommandKind.Pause, HoldsOutput: true));

    /// <inheritdoc />
    public void Stop() => Post(new Command(CommandKind.Stop, HoldsOutput: true));

    /// <inheritdoc />
    public void PlayTrack(int track) => Post(new Command(CommandKind.PlayTrack, track));

    /// <inheritdoc />
    public void Next() => Post(new Command(CommandKind.Next));

    /// <inheritdoc />
    public void Previous() => Post(new Command(CommandKind.Previous));

    /// <inheritdoc />
    public void Skip(TimeSpan delta) =>
        Post(new Command(CommandKind.Skip, delta.Ticks * SectorsPerSecond / TimeSpan.TicksPerSecond));

    /// <inheritdoc />
    public void SeekTo(long lba) => Post(new Command(CommandKind.SeekTo, lba));

    /// <inheritdoc />
    public void StartScan(PlayMode mode) => Post(new Command(CommandKind.StartScan, (long)mode));

    /// <summary>Stops the reader thread (restoring the read speed if it was lowered) and the output.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _output.DeviceLost -= OnDeviceLost;
        _commands.Writer.TryWrite(new Command(CommandKind.Shutdown));
        _cts.Cancel(); // ends a READ CD retry loop early
        Wake();
        _worker.Wait();
        using (var unregistered = new ManualResetEvent(false))
        {
            if (_starveWait.Unregister(unregistered))
            {
                unregistered.WaitOne();
            }
        }

        StopOutput();
        _cts.Dispose();
        _wake.Dispose();
        _starveSignal.Dispose();
    }

    private static int BufferFrames(CdPlayerOptions o) => Math.Max(o.BufferFrames, FramesPerSector);

    private async Task Request(CommandKind kind, CancellationToken ct, bool holdsOutput = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(new Command(kind, Done: done, HoldsOutput: holdsOutput));
        using (ct.Register(() => done.TrySetCanceled(ct)))
        {
            await done.Task.ConfigureAwait(false);
        }
    }

    // Queues a command for the reader thread and cancels the read in progress, so the command does not wait behind a
    // slow READ CD (one SCSI command already sent still runs to its end: the transport cannot abort it). A command that
    // holds the output stops it here, on the caller's thread, and keeps the reader from restarting it until handled.
    private void Post(Command command)
    {
        if (_disposed)
        {
            return;
        }

        if (command.HoldsOutput)
        {
            lock (_outputLock)
            {
                _outputHolds++;
                StopOutputLocked();
            }
        }

        _commands.Writer.TryWrite(command);
        CancelRead();
        Wake();
    }

    // Wakes the reader thread. Safe after Dispose: a DeviceLost work item queued by the output, or a starve wait, can
    // still run after the event has been disposed.
    private void Wake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Disposed: the reader thread has ended.
        }
    }

    private void CancelRead()
    {
        try
        {
            Volatile.Read(ref _readCts)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // That read has just ended.
        }
    }

    private void OnDeviceLost(object? sender, EventArgs e) => Post(new Command(CommandKind.DeviceLost));

    // ---- Audio callback --------------------------------------------------------------------------------------------

    private void Fill(Span<short> dest)
    {
        var ring = _ring;
        var end = Volatile.Read(ref _endOfData) != 0; // read before the ring: "end" means every frame is in it
        var frames = ring.Read(dest);
        if (frames * 2 < dest.Length)
        {
            dest[(frames * 2)..].Clear();
            if (end)
            {
                if (Interlocked.Exchange(ref _drained, 1) == 0)
                {
                    Wake();
                }
            }
            else if (Interlocked.CompareExchange(ref _starved, Volatile.Read(ref _readInFlight) != 0 ? 2 : 1, 0) == 0)
            {
                _starveSignal.Set();
            }
        }
        else if (Volatile.Read(ref _waitingForSpace) != 0 && ring.FreeFrames >= _chunkFrames
                 && Interlocked.Exchange(ref _waitingForSpace, 0) != 0)
        {
            Wake();
        }
    }

    // Thread pool: the callback found the ring empty. Stops the output (the reader restarts it after refilling).
    private void OnStarved()
    {
        PlayerAlert? alert = null;
        lock (_outputLock)
        {
            var kind = Volatile.Read(ref _starved);
            if (kind != 0 && _outputRunning)
            {
                StopOutputLocked();
                alert = kind == 2 ? PlayerAlert.SlowRead : PlayerAlert.Underrun;
                if (kind == 2)
                {
                    Volatile.Write(ref _slowReadElapsed,
                                   _time.GetElapsedTime(Volatile.Read(ref _readStarted)).Ticks);
                }
            }
        }

        if (alert is { } a)
        {
            Alert?.Invoke(this, a);
        }

        if (!_disposed)
        {
            Wake();
        }
    }

    // ---- Output ----------------------------------------------------------------------------------------------------

    private void StopOutput()
    {
        lock (_outputLock)
        {
            StopOutputLocked();
        }
    }

    private void StopOutputLocked()
    {
        if (_outputRunning)
        {
            _outputRunning = false;
            _output.Stop();
        }
    }

    // Starts the output when playing and enough is buffered (or the plan is fully buffered).
    private bool TryStartOutput()
    {
        if (_state != PlayerState.Playing)
        {
            return false;
        }

        var started = false;
        lock (_outputLock)
        {
            if (_outputRunning || _outputHolds > 0
                || Volatile.Read(ref _endOfData) == 0 && _ring.AvailableFrames < _startFrames)
            {
                return false;
            }

            Volatile.Write(ref _starved, 0);
            try
            {
                _output.Start(_fill);
                _outputRunning = true;
                started = true;
            }
#pragma warning disable CA1031 // any failure to open the device means "no output"
            catch (Exception)
#pragma warning restore CA1031
            {
                // Paused below; Play() tries again.
            }
        }

        if (!started)
        {
            SetState(PlayerState.Paused);
            Alert?.Invoke(this, PlayerAlert.NoOutput);
        }

        return true;
    }
}
