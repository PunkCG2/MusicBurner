namespace MusicBurner.Core.Rip;

/// <summary>
/// Encodes one ripped track to a file (CD rip spec §6.3).
/// Input is PCM s16le, stereo interleaved, 44 100 Hz (4 bytes per sample frame).
/// </summary>
public interface IAudioEncoder : IDisposable
{
    /// <summary>Appends PCM; the length must be a multiple of 4 bytes (whole stereo frames).</summary>
    void Write(ReadOnlySpan<byte> pcm);

    /// <summary>Flushes the encoder and writes the container trailer. The file is complete afterwards.</summary>
    void Finish();
}

/// <summary>Creates encoders; <see cref="IAudioEncoder.Dispose"/> without <see cref="IAudioEncoder.Finish"/>
/// leaves an incomplete file that the caller deletes.</summary>
public interface IAudioEncoderFactory
{
    /// <summary>Creates (overwrites) <paramref name="path"/> and prepares an encoder for <paramref name="settings"/>.</summary>
    IAudioEncoder Create(string path, EncodeSettings settings);
}
