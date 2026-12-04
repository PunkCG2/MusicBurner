namespace MusicBurner.Audio;

/// <summary>Why a source file cannot be burned.</summary>
public enum UnsupportedAudioReason
{
    /// <summary>Unknown container, no audio stream, or a codec missing from the minimal FFmpeg build.</summary>
    Format,

    /// <summary>The file is DRM protected (Windows Media DRM).</summary>
    Drm,

    /// <summary>The file is damaged or truncated.</summary>
    Corrupt,

    /// <summary>The file no longer matches the project (its length changed since import).</summary>
    Changed,
}

/// <summary>
/// A source audio file cannot be decoded: unsupported format, DRM protected or corrupt.
/// </summary>
public class UnsupportedAudioException : Exception
{
    public UnsupportedAudioException(string path, UnsupportedAudioReason reason, string message)
        : base(message)
    {
        Path = path;
        Reason = reason;
    }

    public UnsupportedAudioException(string path, UnsupportedAudioReason reason, string message, Exception innerException)
        : base(message, innerException)
    {
        Path = path;
        Reason = reason;
    }

    /// <summary>The offending source file.</summary>
    public string Path { get; }

    /// <summary>Category of the problem.</summary>
    public UnsupportedAudioReason Reason { get; }
}
