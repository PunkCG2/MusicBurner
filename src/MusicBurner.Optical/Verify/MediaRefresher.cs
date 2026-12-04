using System.Buffers.Binary;
using System.Diagnostics;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Verify;

/// <summary>Outcome of <see cref="MediaRefresher.Refresh(MmcDevice, TimeSpan)"/>.</summary>
public enum RefreshResult
{
    /// <summary>The drive reports a TOC with at least one track: verification can start.</summary>
    TocReady,

    /// <summary>No TOC before the timeout, or no medium at all (<see cref="MediaRefresher.NoMediumAttempts"/>): the
    /// caller ejects (START STOP UNIT) and asks the user to close the tray / reinsert the disc.</summary>
    NeedsReload,
}

/// <summary>
/// Step 0 of the verification (spec §9.5): many drives keep seeing a just-burned disc as blank until it is reloaded.
/// Releases exclusive access, then loops TEST UNIT READY + READ TOC format 0 until a TOC appears or the timeout expires.
/// Never ejects: on <see cref="RefreshResult.NeedsReload"/> the caller ejects and prompts the user.
/// </summary>
public static class MediaRefresher
{
    /// <summary>Delay between attempts.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Consecutive "no medium" (02/3Ah) answers after which the refresh gives up at once with
    /// <see cref="RefreshResult.NeedsReload"/>: the disc was ejected (some drives or Windows eject right after a burn),
    /// so waiting for a TOC is pointless until the user reinserts it.
    /// </summary>
    public const int NoMediumAttempts = 3;

    /// <summary>Refreshes with real time (<see cref="Thread.Sleep(TimeSpan)"/> and a stopwatch).</summary>
    public static RefreshResult Refresh(MmcDevice d, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        return Refresh(d, timeout, Thread.Sleep, () => sw.Elapsed, CancellationToken.None);
    }

    /// <summary>Refreshes with an injected <paramref name="delay"/> and <paramref name="elapsed"/> clock (tests).</summary>
    public static RefreshResult Refresh(MmcDevice d, TimeSpan timeout, Action<TimeSpan> delay, Func<TimeSpan> elapsed,
                                        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(delay);
        ArgumentNullException.ThrowIfNull(elapsed);

        d.Transport.ReleaseExclusive();
        var noMedium = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            switch (Probe(d))
            {
                case Toc.Present:
                    return RefreshResult.TocReady;
                case Toc.NoMedium when ++noMedium >= NoMediumAttempts:
                    return RefreshResult.NeedsReload;
                case Toc.NoMedium:
                    break;
                default:
                    noMedium = 0;
                    break;
            }

            if (elapsed() >= timeout)
            {
                return RefreshResult.NeedsReload;
            }

            delay(RetryDelay);
        }
    }

    private enum Toc
    {
        Absent,
        Present,
        NoMedium,
    }

    private static Toc Probe(MmcDevice d)
    {
        try
        {
            d.TestUnitReady();
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 2, Asc: 0x3A })
        {
            return Toc.NoMedium;
        }
        catch (OpticalException)
        {
            return Toc.Absent;
        }

        return TocPresent(d) ? Toc.Present : Toc.Absent;
    }

    private static bool TocPresent(MmcDevice d)
    {
        try
        {
            var toc = d.ReadToc(0, 1);

            // Header (4 bytes) + at least one track descriptor and the lead-out descriptor (8 bytes each).
            if (toc.Length < 4 + 16)
            {
                return false;
            }

            var len = BinaryPrimitives.ReadUInt16BigEndian(toc) + 2;
            return len >= 4 + 16 && toc[2] >= 1 && toc[3] >= toc[2];
        }
        catch (OpticalException)
        {
            // Not ready, no medium, blank disc (READ TOC rejected)…: try again until the timeout.
            return false;
        }
    }
}
