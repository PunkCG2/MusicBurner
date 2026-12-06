namespace MusicBurner.Optical.Play;

/// <summary>How the player walks the disc.</summary>
public enum PlayMode
{
    /// <summary>Plays straight through to the end of the last audio track.</summary>
    Normal,

    /// <summary>Plays the first N seconds of each audio track, from index 1.</summary>
    IntroScan,

    /// <summary>Plays N seconds on each side of every track change.</summary>
    AcrossChanges,
}

/// <summary>A run of sectors the player reads without a jump.</summary>
/// <param name="StartLba">First LBA of the segment.</param>
/// <param name="EndLba">Exclusive end LBA.</param>
public readonly record struct PlaySegment(long StartLba, long EndLba);

/// <summary>
/// Turns a <see cref="DiscToc"/> and a <see cref="PlayMode"/> into an ordered list of non-overlapping
/// <see cref="PlaySegment"/>s, and resolves next/previous and track position (design §5.2). Segments never pass the
/// <see cref="TocTrack.EndLba"/> of the last audio track, so a CD-Extra never reads into its session gap. Pure code:
/// no drive access.
/// </summary>
public sealed class PlaybackPlan
{
    /// <summary>Sectors per second of CD-DA.</summary>
    private const int SectorsPerSecond = 75;

    /// <summary>"Previous" restarts the current track once this many sectors (3 s) have played.</summary>
    private const int RestartThresholdSectors = 3 * SectorsPerSecond;

    private readonly IReadOnlyList<TocTrack> _audio;

    private PlaybackPlan(PlayMode mode, IReadOnlyList<PlaySegment> segments, IReadOnlyList<TocTrack> audio)
    {
        Mode = mode;
        Segments = segments;
        _audio = audio;
    }

    /// <summary>The mode the plan was built for.</summary>
    public PlayMode Mode { get; }

    /// <summary>The segments to play, ascending and non-overlapping (each start ≥ the previous end).</summary>
    public IReadOnlyList<PlaySegment> Segments { get; }

    /// <summary>
    /// One segment from index 1 of <paramref name="fromTrack"/> (or the first audio track after it) to the end of the
    /// last audio track. Empty when no audio track has a number ≥ <paramref name="fromTrack"/>.
    /// </summary>
    public static PlaybackPlan Normal(DiscToc toc, int fromTrack)
    {
        ArgumentNullException.ThrowIfNull(toc);
        var audio = toc.AudioTracks;
        var first = FirstFrom(audio, fromTrack);
        PlaySegment[] segments = first < 0 ? [] : [new PlaySegment(audio[first].StartLba, audio[^1].EndLba)];
        return new PlaybackPlan(PlayMode.Normal, segments, audio);
    }

    /// <summary>
    /// For each audio track from <paramref name="fromTrack"/>: <paramref name="seconds"/> s from index 1, clipped to the
    /// track's end.
    /// </summary>
    public static PlaybackPlan IntroScan(DiscToc toc, int fromTrack, int seconds)
    {
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        var audio = toc.AudioTracks;
        var span = (long)seconds * SectorsPerSecond;
        var segments = new List<PlaySegment>();
        var first = FirstFrom(audio, fromTrack);
        for (var i = first < 0 ? audio.Count : first; i < audio.Count; i++)
        {
            var t = audio[i];
            segments.Add(new PlaySegment(t.StartLba, Math.Min(t.EndLba, t.StartLba + span)));
        }

        return new PlaybackPlan(PlayMode.IntroScan, segments, audio);
    }

    /// <summary>
    /// For each change between consecutive audio tracks <c>i → i+1</c>:
    /// <c>[max(start(i), start(i+1) − N·75), min(end(i+1), start(i+1) + N·75))</c>, a segment that would start before the
    /// previous one ends having its start moved to that end. With the first audio track selected it begins at the first
    /// change; otherwise at the change into <paramref name="fromTrack"/>.
    /// </summary>
    public static PlaybackPlan AcrossChanges(DiscToc toc, int fromTrack, int seconds)
    {
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        var audio = toc.AudioTracks;
        var span = (long)seconds * SectorsPerSecond;
        var segments = new List<PlaySegment>();
        var first = FirstFrom(audio, fromTrack);
        var previousEnd = long.MinValue;
        for (var i = first < 0 ? audio.Count : Math.Max(first, 1); i < audio.Count; i++)
        {
            var (before, into) = (audio[i - 1], audio[i]);
            var start = Math.Max(Math.Max(before.StartLba, into.StartLba - span), previousEnd);
            var end = Math.Min(into.EndLba, into.StartLba + span);
            if (start < end)
            {
                segments.Add(new PlaySegment(start, end));
                previousEnd = end;
            }
        }

        return new PlaybackPlan(PlayMode.AcrossChanges, segments, audio);
    }

    /// <summary>Index of the segment whose <c>[StartLba, EndLba)</c> contains <paramref name="lba"/>; −1 if none.</summary>
    public int SegmentAt(long lba)
    {
        for (var i = 0; i < Segments.Count; i++)
        {
            if (lba >= Segments[i].StartLba && lba < Segments[i].EndLba)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Where "next" jumps from <paramref name="lba"/>: in <see cref="PlayMode.Normal"/>, index 1 of the next audio
    /// track; in the scans, the start of the next segment. −1 when there is none.
    /// </summary>
    public long NextStart(long lba)
    {
        if (Mode == PlayMode.Normal)
        {
            foreach (var t in _audio)
            {
                if (t.StartLba > lba)
                {
                    return t.StartLba;
                }
            }

            return -1;
        }

        foreach (var s in Segments)
        {
            if (s.StartLba > lba)
            {
                return s.StartLba;
            }
        }

        return -1;
    }

    /// <summary>
    /// Where "previous" jumps from <paramref name="lba"/>. In <see cref="PlayMode.Normal"/>: index 1 of the current
    /// track once 3 s (225 sectors) of it have played, otherwise index 1 of the previous audio track (the first track
    /// restarts itself). In the scans: the start of the previous segment (the first segment restarts itself).
    /// −1 when the plan has nothing to play.
    /// </summary>
    public long PreviousStart(long lba)
    {
        if (Mode == PlayMode.Normal)
        {
            if (_audio.Count == 0)
            {
                return -1;
            }

            var current = LastStartingAtOrBefore(_audio.Count, i => _audio[i].StartLba, lba);
            if (current < 0)
            {
                return _audio[0].StartLba;
            }

            var start = _audio[current].StartLba;
            return lba - start >= RestartThresholdSectors ? start : _audio[Math.Max(current - 1, 0)].StartLba;
        }

        if (Segments.Count == 0)
        {
            return -1;
        }

        var segment = LastStartingAtOrBefore(Segments.Count, i => Segments[i].StartLba, lba);
        return Segments[Math.Max(segment - 1, 0)].StartLba;
    }

    /// <summary>
    /// The audio track whose <c>[StartLba, EndLba)</c> contains <paramref name="lba"/>, the time into it
    /// (<c>(lba − StartLba) / 75</c>, never negative: the pause before a track counts as the end of the previous one)
    /// and its length. <c>(0, 0, 0)</c> when no audio track contains <paramref name="lba"/>.
    /// </summary>
    public static (int Track, TimeSpan InTrack, TimeSpan Length) Locate(DiscToc toc, long lba)
    {
        ArgumentNullException.ThrowIfNull(toc);
        foreach (var t in toc.Tracks)
        {
            if (t.IsAudio && lba >= t.StartLba && lba < t.EndLba)
            {
                return (t.Number, SectorsToTime(lba - t.StartLba), SectorsToTime(t.EndLba - t.StartLba));
            }
        }

        return (0, TimeSpan.Zero, TimeSpan.Zero);
    }

    private static TimeSpan SectorsToTime(long sectors) =>
        TimeSpan.FromTicks(sectors * TimeSpan.TicksPerSecond / SectorsPerSecond);

    /// <summary>Index of the first audio track numbered ≥ <paramref name="fromTrack"/>; −1 if none.</summary>
    private static int FirstFrom(IReadOnlyList<TocTrack> audio, int fromTrack)
    {
        for (var i = 0; i < audio.Count; i++)
        {
            if (audio[i].Number >= fromTrack)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Index of the last of <paramref name="count"/> ascending starts that is ≤ <paramref name="lba"/>; −1 if none.</summary>
    private static int LastStartingAtOrBefore(int count, Func<int, long> startAt, long lba)
    {
        var found = -1;
        for (var i = 0; i < count && startAt(i) <= lba; i++)
        {
            found = i;
        }

        return found;
    }
}
