namespace MusicBurner.Core.Audio;

/// <summary>Full-disc PCM image: s16le stereo, 4 bytes per frame. Frame 0 corresponds to LBA −150 (track 1 pregap).</summary>
public interface IPcmImage
{
    /// <summary>Total number of frames in the image.</summary>
    long TotalFrames { get; }

    /// <summary>Reads frames starting at <paramref name="frameOffset"/> into <paramref name="dest"/>; returns bytes written.</summary>
    int Read(long frameOffset, Span<byte> dest);
}
