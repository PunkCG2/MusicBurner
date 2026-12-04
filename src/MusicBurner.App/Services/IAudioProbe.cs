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
/// App-side seam over <c>MusicBurner.Audio.AudioProbe</c> (Task 9). The real adapter is wired at
/// integration; until then <see cref="InterimAudioProbe"/> is registered.
/// </remarks>
public interface IAudioProbe
{
    /// <summary>Probes <paramref name="path"/>.</summary>
    /// <exception cref="Exception">The file is missing, unsupported or corrupt.</exception>
    AudioInfo Probe(string path);
}

/// <summary>
/// Stand-in probe until the FFmpeg-based <c>AudioProbe</c> (Task 9) is integrated: reads the container
/// header with TagLib# (duration and codec). Its length is approximate (no gapless trimming); the real
/// probe replaces it.
/// </summary>
public sealed class InterimAudioProbe : IAudioProbe
{
    /// <inheritdoc />
    public AudioInfo Probe(string path)
    {
        using var file = TagLib.File.Create(path);
        var props = file.Properties ?? throw new InvalidDataException("No audio stream.");
        if ((props.MediaTypes & TagLib.MediaTypes.Audio) == 0 || props.Duration <= TimeSpan.Zero)
        {
            throw new InvalidDataException("No audio stream.");
        }

        var codec = props.Codecs.FirstOrDefault(c => c is not null)?.Description ?? Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        return new AudioInfo((long)Math.Round(props.Duration.TotalSeconds * 44100), codec);
    }
}
