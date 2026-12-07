using MusicBurner.Core.Model;

namespace MusicBurner.Optical.Play;

/// <summary>What the player is doing (design §5.2, §5.3).</summary>
public enum PlayerState
{
    /// <summary>No disc in the drive, or the player is unloaded.</summary>
    NoDisc,

    /// <summary>A disc without audio tracks (blank, data, MP3-CD).</summary>
    NotAudio,

    /// <summary>Reading the TOC.</summary>
    Loading,

    /// <summary>Audio disc loaded, not playing; the position is the start of <see cref="ICdPlayer.SelectedTrack"/>.</summary>
    Stopped,

    /// <summary>Playing (or buffering before the output starts).</summary>
    Playing,

    /// <summary>Paused; <see cref="ICdPlayer.Play"/> resumes.</summary>
    Paused,
}

/// <summary>Problems the player reports to the UI (design §6.2, §6.5).</summary>
public enum PlayerAlert
{
    /// <summary>Sectors could not be read after retries; they play as silence.</summary>
    ReadError,

    /// <summary>The buffer ran dry while a READ CD was in progress: a disc problem. The output pauses and refills.</summary>
    SlowRead,

    /// <summary>The buffer ran dry with no READ CD in progress: an application problem. The output pauses and refills.</summary>
    Underrun,

    /// <summary>The audio output device was lost; the player paused.</summary>
    NoOutput,

    /// <summary>The disc was removed or changed during playback; the player is in <see cref="PlayerState.NoDisc"/>.</summary>
    DiscLost,
}

/// <summary>Position of what is being heard.</summary>
/// <param name="Track">Audio track number (0 when the LBA is in no audio track).</param>
/// <param name="InTrack">Time from index 1 of the track.</param>
/// <param name="TrackLength">Length of the track (index 1 to the next index 1).</param>
/// <param name="Lba">LBA of the sector being heard.</param>
public sealed record PlayerPosition(int Track, TimeSpan InTrack, TimeSpan TrackLength, long Lba);

/// <summary>Player settings.</summary>
/// <param name="IntroSeconds">Seconds of each track in Intro scan.</param>
/// <param name="AcrossSeconds">Seconds on each side of a track change in Across changes.</param>
/// <param name="BufferFrames">Read-ahead buffer, in stereo frames (3 s).</param>
/// <param name="RefillFrames">Frames buffered before the output starts or restarts after running dry (1 s).</param>
/// <param name="ReadKBps">Read speed requested with SET CD SPEED while playing (706 kB/s = 4x).</param>
public sealed record CdPlayerOptions(int IntroSeconds = 10, int AcrossSeconds = 5, int BufferFrames = 132300,
                                     int RefillFrames = 44100, int ReadKBps = 706);

/// <summary>
/// CD player engine: reads CD-DA from the drive ahead of the audio output and drives a <see cref="PlaybackPlan"/>.
/// Transport methods only queue a command and return at once; the work happens on the player's reader thread.
/// Events are raised from worker threads, never from the UI thread.
/// </summary>
public interface ICdPlayer : IDisposable
{
    /// <summary>Current state.</summary>
    PlayerState State { get; }

    /// <summary>TOC of the loaded disc; null with no disc.</summary>
    DiscToc? Toc { get; }

    /// <summary>CD-Text of the loaded disc keyed by (field, track; 0 = disc); empty until <see cref="CdTextLoaded"/>.</summary>
    IReadOnlyDictionary<(CdTextField, int), string> CdText { get; }

    /// <summary>How the disc is walked.</summary>
    PlayMode Mode { get; }

    /// <summary>Track playing (while playing or paused) or that <see cref="Play"/> starts from (when stopped).</summary>
    int SelectedTrack { get; }

    /// <summary>Position of what is being heard; null with no audio disc loaded.</summary>
    PlayerPosition? Position { get; }

    /// <summary>
    /// The CD-Text of the loaded disc is still to be read (or being read). READ TOC format 5 takes seconds, so the player
    /// never reads it while playing: only while stopped or paused, after a short idle time without commands. Until it
    /// becomes false (<see cref="CdTextLoaded"/>, or <see cref="StateChanged"/> on unload or disc loss) the player may
    /// send commands to the drive even when not playing.
    /// </summary>
    bool CdTextPending { get; }

    /// <summary>
    /// How long the READ CD in progress had been running when the last <see cref="PlayerAlert.SlowRead"/> was raised
    /// (<see cref="TimeSpan.Zero"/> before any).
    /// </summary>
    TimeSpan SlowReadElapsed { get; }

    /// <summary>Settings. Durations apply to the next scan; buffer sizes to the next <see cref="LoadAsync"/>.</summary>
    CdPlayerOptions Options { get; set; }

    /// <summary>
    /// Reads the TOC: the state becomes <see cref="PlayerState.Stopped"/>, <see cref="PlayerState.NotAudio"/> or
    /// <see cref="PlayerState.NoDisc"/>. The CD-Text is read afterwards, while not playing (<see cref="CdTextPending"/>,
    /// <see cref="CdTextLoaded"/>).
    /// </summary>
    Task LoadAsync(CancellationToken ct);

    /// <summary>Plays from the current position (stopped: from <see cref="SelectedTrack"/>; paused: resumes).</summary>
    void Play();

    /// <summary>Pauses.</summary>
    void Pause();

    /// <summary>Stops and returns to the start of <see cref="SelectedTrack"/>.</summary>
    void Stop();

    /// <summary>Plays <paramref name="track"/> from index 1 in <see cref="PlayMode.Normal"/>.</summary>
    void PlayTrack(int track);

    /// <summary>Next track (in a scan: next segment).</summary>
    void Next();

    /// <summary>Previous track, or the start of the current one after 3 s (in a scan: previous segment).</summary>
    void Previous();

    /// <summary>Moves the position by <paramref name="delta"/>.</summary>
    void Skip(TimeSpan delta);

    /// <summary>Moves the position to <paramref name="lba"/>.</summary>
    void SeekTo(long lba);

    /// <summary>Starts <paramref name="mode"/> from <see cref="SelectedTrack"/> and plays.</summary>
    void StartScan(PlayMode mode);

    /// <summary>Stops, restores the maximum read speed and releases the drive; the state becomes <see cref="PlayerState.NoDisc"/>.</summary>
    Task UnloadAsync();

    /// <summary>Stops, restores the maximum read speed and ejects the disc; the state becomes <see cref="PlayerState.NoDisc"/>.</summary>
    Task EjectAsync();

    /// <summary>Raised when <see cref="State"/>, <see cref="Toc"/>, <see cref="Mode"/> or the stopped <see cref="SelectedTrack"/> changes.</summary>
    event EventHandler? StateChanged;

    /// <summary>Raised when the CD-Text has been read (possibly empty).</summary>
    event EventHandler? CdTextLoaded;

    /// <summary>Raised for read problems and output loss.</summary>
    event EventHandler<PlayerAlert>? Alert;
}
