namespace MusicBurner.Core.Audio;

/// <summary>
/// Fills <paramref name="interleaved"/> completely with PCM samples: 44 100 Hz, signed 16-bit, 2 channels interleaved
/// (left, right). Called on the real-time audio thread: it must not block, allocate or throw.
/// </summary>
public delegate void AudioFill(Span<short> interleaved);

/// <summary>
/// Audio output device (44 100 Hz, s16, stereo interleaved) that pulls samples through an <see cref="AudioFill"/>
/// callback.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Opens the default output device if needed and starts requesting samples from <paramref name="fill"/>.</summary>
    void Start(AudioFill fill);

    /// <summary>Stops the callbacks. When this method returns, no <see cref="AudioFill"/> call is in progress.</summary>
    void Stop();

    /// <summary>Whether the output is currently requesting samples.</summary>
    bool IsRunning { get; }

    /// <summary>Raised when the output device is lost (unplugged, disabled). Raised off the audio thread.</summary>
    event EventHandler? DeviceLost;
}
