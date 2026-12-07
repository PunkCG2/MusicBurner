using MusicBurner.Audio.Native;
using MusicBurner.Core.Rip;

namespace MusicBurner.Audio.Encoding;

/// <summary>Creates <see cref="FfmpegEncoder"/> instances (CD rip spec §6.3).</summary>
public sealed class FfmpegEncoderFactory : IAudioEncoderFactory
{
    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException">A quality value of <paramref name="settings"/> is out of range.</exception>
    /// <exception cref="AudioBackendException">FFmpeg is missing or could not create the file.</exception>
    /// <remarks>The encoder validates <paramref name="settings"/> and calls <see cref="FfmpegLoader.EnsureLoaded"/>.</remarks>
    public IAudioEncoder Create(string path, EncodeSettings settings) => new FfmpegEncoder(path, settings);
}
