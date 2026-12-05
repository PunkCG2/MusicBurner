using MusicBurner.Core.Layout;

namespace MusicBurner.Optical.Verify;

/// <summary>A half-open range of disc sectors [<see cref="Start"/>, <see cref="End"/>).</summary>
public readonly record struct SectorRange(long Start, long End)
{
    /// <summary>Sectors in the range.</summary>
    public long Length => End - Start;
}

/// <summary>
/// Sampling plan of the quick verification (<see cref="Core.Model.VerifyMode.Quick"/>): per track the first
/// <see cref="HeadSectors"/> and the last <see cref="TailSectors"/> sectors of its audio (index 1 to the end) plus
/// <see cref="Windows"/> windows of <see cref="WindowSectors"/> sectors evenly spaced in between (equal free gaps
/// before, between and after them). The head window also covers the track's pregap. A track whose audio is not longer
/// than the sum of the windows is planned whole. Defaults: 10 s head, 10 s tail, 3 windows of 5 s (35 s per track).
/// </summary>
public sealed record VerifySampling(int HeadSectors = 750, int TailSectors = 750, int Windows = 3, int WindowSectors = 375)
{
    /// <summary>The default plan (10 s + 3 × 5 s + 10 s per track).</summary>
    public static VerifySampling Default { get; } = new();

    /// <summary>
    /// Sectors planned for comparison: sorted, non-overlapping, non-adjacent ranges within the tracks'
    /// [max(0, index 0), end) ranges.
    /// </summary>
    public IReadOnlyList<SectorRange> Plan(DiscLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        long head = Math.Max(0, HeadSectors);
        long tail = Math.Max(0, TailSectors);
        long windows = Math.Max(0, Windows);
        long size = Math.Max(0, WindowSectors);
        var sampled = head + tail + (windows * size);

        var ranges = new List<SectorRange>();
        foreach (var tr in layout.Tracks)
        {
            var start = Math.Max(0, tr.Index0Lba);
            var audio = Math.Max(start, tr.Index1Lba);
            var end = tr.EndLba;
            if (end <= start)
            {
                continue;
            }

            if (end - audio <= sampled)
            {
                ranges.Add(new SectorRange(start, end));
                continue;
            }

            var gapStart = audio + head;
            ranges.Add(new SectorRange(start, gapStart));
            var free = end - tail - gapStart - (windows * size); // > 0: the audio is longer than the sum
            for (long i = 1; i <= windows; i++)
            {
                var ws = gapStart + (free * i / (windows + 1)) + ((i - 1) * size);
                ranges.Add(new SectorRange(ws, ws + size));
            }

            ranges.Add(new SectorRange(end - tail, end));
        }

        return Merge(ranges);
    }

    /// <summary>Sectors of the tracks' [max(0, index 0), end) ranges: what a full verification compares.</summary>
    public static long TrackSectors(DiscLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.Tracks.Sum(tr => Math.Max(0, tr.EndLba - Math.Max(0, tr.Index0Lba)));
    }

    /// <summary>Sorts and merges overlapping or adjacent ranges; drops empty ones.</summary>
    internal static List<SectorRange> Merge(IEnumerable<SectorRange> ranges)
    {
        var result = new List<SectorRange>();
        foreach (var r in ranges.Where(r => r.End > r.Start).OrderBy(r => r.Start))
        {
            if (result.Count > 0 && r.Start <= result[^1].End)
            {
                result[^1] = result[^1] with { End = Math.Max(result[^1].End, r.End) };
            }
            else
            {
                result.Add(r);
            }
        }

        return result;
    }
}
