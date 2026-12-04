namespace MusicBurner.Optical.Verify;

/// <summary>
/// Finds the drive read offset (spec §9.5) by locating the expected audio's first non-silent block in the read data.
/// </summary>
/// <remarks>
/// Both spans are interleaved stereo s16 (L, R, L, R…) and start at the same nominal disc position. A "sample" is one
/// stereo frame (4 bytes), as in the usual CD read-offset convention. The result <c>o</c> satisfies
/// <c>read[k] == expected[k + o]</c> (per stereo sample): a drive with offset +667 returns audio 667 samples later than
/// requested.
/// </remarks>
public static class OffsetFinder
{
    /// <summary>Samples (stereo frames) per CD sector.</summary>
    public const int SamplesPerSector = 588;

    /// <summary>Default search window: ±5 sectors.</summary>
    public const int DefaultWindowSamples = 5 * SamplesPerSector;

    /// <summary>
    /// Anchors on the first non-silent sample of <paramref name="expected"/>; see
    /// <see cref="Find(ReadOnlySpan{short}, ReadOnlySpan{short}, int, int)"/>. Returns null when
    /// <paramref name="expected"/> is silent or no offset matches.
    /// </summary>
    public static int? Find(ReadOnlySpan<short> expected, ReadOnlySpan<short> read, int windowSamples)
    {
        var nonZero = expected.IndexOfAnyExcept((short)0);
        return nonZero < 0 ? null : Find(expected, read, windowSamples, nonZero / 2);
    }

    /// <summary>
    /// Compares the block of up to one sector that starts at <paramref name="anchorSample"/> of
    /// <paramref name="expected"/>, together with up to one sector of the samples preceding it (typically silence; this
    /// rejects shifts by a multiple of a periodic signal's period), with <paramref name="read"/> at every offset within
    /// ±<paramref name="windowSamples"/>. When a positive offset would place the anchor before the start of
    /// <paramref name="read"/>, the block starts at the first expected sample the read can contain instead (it must
    /// still hold audio). Returns the exact-match offset with the smallest magnitude (positive first on ties), or null.
    /// </summary>
    public static int? Find(ReadOnlySpan<short> expected, ReadOnlySpan<short> read, int windowSamples, int anchorSample)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowSamples);
        ArgumentOutOfRangeException.ThrowIfNegative(anchorSample);

        for (var magnitude = 0; magnitude <= windowSamples; magnitude++)
        {
            if (Matches(expected, read, anchorSample, magnitude))
            {
                return magnitude;
            }

            if (magnitude > 0 && Matches(expected, read, anchorSample, -magnitude))
            {
                return -magnitude;
            }
        }

        return null;
    }

    // read[k] == expected[k + o]: expected sample e appears in the read at k = e − o. The block starts at the anchor,
    // or at sample o when the anchor would fall before the start of the read (positive offset with audio from sample
    // 0), and is extended backwards by up to one sector of context; a block whose own part is entirely silent proves
    // nothing and never matches.
    private static bool Matches(ReadOnlySpan<short> expected, ReadOnlySpan<short> read, int anchor, int offset)
    {
        var start = Math.Max(anchor, offset);
        var samples = Math.Min(SamplesPerSector, expected.Length / 2 - start);
        if (samples <= 0 || start - offset + samples > read.Length / 2)
        {
            return false;
        }

        if (expected.Slice(start * 2, samples * 2).IndexOfAnyExcept((short)0) < 0)
        {
            return false;
        }

        var pre = Math.Min(SamplesPerSector, Math.Min(start, start - offset));
        var from = start - pre;
        return read.Slice((from - offset) * 2, (pre + samples) * 2).SequenceEqual(expected.Slice(from * 2, (pre + samples) * 2));
    }
}
