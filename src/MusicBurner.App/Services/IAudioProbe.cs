namespace MusicBurner.App.Services;

/// <summary>Length and codec of a decodable audio file, as seen by the UI.</summary>
/// <param name="Frames44k">Length in 44.1 kHz frames (samples per channel) after resampling.</param>
/// <param name="Codec">Short codec name, e.g. "FLAC" or "MP3".</param>
public sealed record AudioInfo(long Frames44k, string Codec);

/// <summary>
/// Probes an audio file before it is added to the project. Implementations throw for unsupported or
/// corrupt files; <see cref="ImportService"/> reports those as rejected with the exception message.
/// </summary>
/// <remarks>
/// App-side seam over <c>MusicBurner.Audio.AudioProbe</c>; <see cref="AudioProbeAdapter"/> is the real implementation.
/// </remarks>
public interface IAudioProbe
{
    /// <summary>Probes <paramref name="path"/>.</summary>
    /// <exception cref="Exception">The file is missing, unsupported or corrupt.</exception>
    AudioInfo Probe(string path);
}

/// <summary>
/// Real probe: <see cref="MusicBurner.Audio.AudioProbe"/> decodes the whole file (exact gapless length, damage
/// detection). Unsupported, DRM-protected and corrupt files are rejected with a localized reason.
/// </summary>
public sealed class AudioProbeAdapter : IAudioProbe
{
    /// <inheritdoc />
    public AudioInfo Probe(string path)
    {
        try
        {
            var info = MusicBurner.Audio.AudioProbe.Probe(path);
            return new AudioInfo(info.Frames44k, info.Codec.ToUpperInvariant());
        }
        catch (MusicBurner.Audio.UnsupportedAudioException ex)
        {
            throw new InvalidDataException(BurnMessages.ForAudio(ex), ex);
        }
    }
}