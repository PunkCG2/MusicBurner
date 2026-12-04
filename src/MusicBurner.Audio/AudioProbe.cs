namespace MusicBurner.Audio;

/// <summary>Result of <see cref="AudioProbe.Probe"/>.</summary>
/// <param name="Frames44k">Exact length after decoding (and gapless trimming), in 44.1 kHz frames.
/// This is the value for <c>TrackItem.SourceFrames</c>.</param>
/// <param name="SampleRate">Source sample rate in Hz.</param>
/// <param name="Bits">Stored bit depth, or the decoder sample size when the format has none (lossy codecs).</param>
/// <param name="Channels">Source channel count.</param>
/// <param name="Codec">FFmpeg codec name ("mp3", "flac", "pcm_s16le", "wmav2", ...).</param>
/// <param name="HasGaplessInfo">False for lossy files without encoder delay/padding information
/// (MP3 without a LAME/Xing header, WMA): they are accepted as decoded.</param>
/// <param name="DamagedFrames">Damaged frames of a lossy file that were skipped (the file is still
/// usable, but the UI should warn). Always 0 for lossless files, which are rejected instead.</param>
public sealed record AudioInfo(long Frames44k, int SampleRate, int Bits, int Channels, string Codec, bool HasGaplessInfo,
                               int DamagedFrames = 0);

/// <summary>Reads the format and exact decoded length of a source file (spec §8).</summary>
public static class AudioProbe
{
    /// <summary>CD sample rate.</summary>
    public const int CdSampleRate = 44100;

    /// <summary>
    /// Decodes <paramref name="path"/> completely to obtain its exact length; this also detects
    /// truncated and damaged files.
    /// </summary>
    /// <exception cref="UnsupportedAudioException">Unsupported format, WMA with DRM, or corrupt file.</exception>
    /// <exception cref="Native.AudioBackendException">FFmpeg could not be loaded.</exception>
    public static AudioInfo Probe(string path, CancellationToken cancellationToken = default)
    {
        using var decoder = TrackDecoder.Open(path);
        while (decoder.ReadFrame())
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return new AudioInfo(
            To44k(decoder.DecodedFrames, decoder.SampleRate),
            decoder.SampleRate,
            decoder.BitsPerSample,
            decoder.Channels,
            decoder.Codec,
            decoder.HasGaplessInfo,
            decoder.DamagedFrames);
    }

    /// <summary>Length in 44.1 kHz frames of <paramref name="frames"/> at <paramref name="sampleRate"/> (rounded).</summary>
    public static long To44k(long frames, int sampleRate) =>
        sampleRate == CdSampleRate
            ? frames
            : (long)Math.Round(frames * (double)CdSampleRate / sampleRate, MidpointRounding.AwayFromZero);
}
