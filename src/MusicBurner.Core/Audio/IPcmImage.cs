namespace MusicBurner.Core.Audio;

/// <summary>
/// Full-disc PCM image: s16le stereo, 4 bytes per frame. Frame 0 corresponds to LBA −150 (track 1 pregap).
/// The image covers the whole program area including pregaps, initial silence and pauses:
/// <c>TotalFrames == (DiscLayout.LeadOutLba + 150) * 588</c>. Any frames between one track's audio end and the
/// next track's <c>AudioFrameOffset</c> are silence (zero) supplied by the image.
/// </summary>
public interface IPcmImage
{
    /// <summary>Total number of frames in the image.</summary>
    long TotalFrames { get; }

    /// <summary>
    /// Reads frames starting at <paramref name="frameOffset"/> into <paramref name="dest"/>.
    /// <paramref name="dest"/> length must be a multiple of 4. Returns bytes written (multiple of 4); fewer than
    /// requested only at the end of the image; 0 at or past <see cref="TotalFrames"/>.
    /// </summary>
    int Read(long frameOffset, Span<byte> dest);
}
