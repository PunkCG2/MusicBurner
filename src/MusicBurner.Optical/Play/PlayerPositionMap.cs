namespace MusicBurner.Optical.Play;

/// <summary>
/// Maps frames delivered to the audio output (<see cref="MusicBurner.Core.Audio.PcmRing.TotalReadFrames"/>) to the LBA
/// they came from. The reader adds a mark <c>(frame, lba)</c> wherever the audio it writes is not contiguous on the
/// disc (a seek, a jump between scan segments); between marks one sector is 588 frames. Written by the reader thread
/// only; read from any thread (the marks array is replaced, never changed in place).
/// </summary>
internal sealed class PlayerPositionMap
{
    /// <summary>Stereo frames per CD-DA sector.</summary>
    public const int FramesPerSector = 588;

    private volatile Mark[] _marks = [new(0, 0)];

    /// <summary>Forgets every mark: frame <paramref name="frame"/> is LBA <paramref name="lba"/>.</summary>
    public void Reset(long frame, long lba) => _marks = [new(frame, lba)];

    /// <summary>
    /// Records that frame <paramref name="frame"/> is LBA <paramref name="lba"/>. Marks at or after
    /// <paramref name="frame"/> are replaced.
    /// </summary>
    public void Add(long frame, long lba)
    {
        var old = _marks;
        var keep = old.Length;
        while (keep > 0 && old[keep - 1].Frame >= frame)
        {
            keep--;
        }

        var marks = new Mark[keep + 1];
        Array.Copy(old, marks, keep);
        marks[keep] = new Mark(frame, lba);
        _marks = marks;
    }

    /// <summary>
    /// LBA being heard after <paramref name="framesRead"/> frames were delivered: the sector of the last frame
    /// delivered, or the first mark's LBA when nothing has been delivered since it.
    /// </summary>
    public long LbaHeard(long framesRead) => LbaAt(framesRead - 1);

    /// <summary>LBA of the sector that frame <paramref name="frame"/> belongs to (frames before the first mark: its LBA).</summary>
    public long LbaAt(long frame)
    {
        var marks = _marks;
        for (var i = marks.Length - 1; i > 0; i--)
        {
            if (marks[i].Frame <= frame)
            {
                return marks[i].Lba + (frame - marks[i].Frame) / FramesPerSector;
            }
        }

        return marks[0].Lba + Math.Max(0, frame - marks[0].Frame) / FramesPerSector;
    }

    private readonly record struct Mark(long Frame, long Lba);
}
