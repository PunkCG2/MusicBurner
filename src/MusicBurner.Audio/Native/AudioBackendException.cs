namespace MusicBurner.Audio.Native;

/// <summary>
/// The native audio backend (FFmpeg, or miniaudio for playback) could not be found, loaded or initialized.
/// </summary>
public class AudioBackendException : Exception
{
    public AudioBackendException(string message) : base(message) { }

    public AudioBackendException(string message, Exception innerException) : base(message, innerException) { }
}
