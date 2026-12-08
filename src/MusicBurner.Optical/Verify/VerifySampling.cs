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
/// windows evenly spaced in between (equal free gaps before, between and after them). The head window also covers the
/// track's pregap. The windows hold at least <see cref="Windows"/> × <see cref="WindowSectors"/> sectors; when
/// <see cref="Fraction"/> of the track's audio is more than head + tail + that, the windows grow to reach it, as more
/// windows of about <see cref="WindowSectors"/> sectors each. A track whose audio is not longer than the planned sum is
/// planned whole. Defaults: 10 s head, 10 s tail, at least 3 windows of 5 s, and at least 25 % of each track's audio
/// (60 s of a 4 min track).
/// </summary>
public sealed record VerifySampling(
    int HeadSectors = 750, int TailSectors = 750, int Windows = 3, int WindowSectors = 375, double Fraction = 0.25)
{
    /// <summary>The default plan (10 s + at least 3 × 5 s + 10 s, and at least 25 % of each track).</summary>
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
        long minWindows = Math.Max(0, Windows);
        long size = Math.Max(0, WindowSectors);
        var fraction = double.IsFinite(Fraction) ? Math.Clamp(Fraction, 0, 1) : 0;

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

            // Sectors for the windows: the minimum, or what reaches Fraction of the audio.
            var inner = Math.Max(minWindows * size, (long)Math.Ceiling(fraction * (end - audio)) - head - tail);
            if (end - audio <= head + tail + inner)
            {
                ranges.Add(new SectorRange(start, end));
                continue;
            }

            var windows = inner <= minWindows * size || size == 0
                ? minWindows
                : Math.Max(minWindows, (inner + size - 1) / size);
            var gapStart = audio + head;
            ranges.Add(new SectorRange(start, gapStart));
            var free = end - tail - gapStart - inner; // > 0: the audio is longer than the sum
            for (long i = 1; i <= windows; i++)
            {
                var before = inner * (i - 1) / windows; // window sectors placed before this one
                var ws = gapStart + (free * i / (windows + 1)) + before;
                ranges.Add(new SectorRange(ws, ws + (inner * i / windows) - before));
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
