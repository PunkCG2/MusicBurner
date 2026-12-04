namespace MusicBurner.Optical.Mmc;

/// <summary>Outcome of <see cref="ReadyWaiter.Wait"/>.</summary>
public enum ReadyState
{
    /// <summary>TEST UNIT READY succeeded.</summary>
    Ready,

    /// <summary>MEDIUM NOT PRESENT (ASC 3Ah).</summary>
    NoMedium,
}

/// <summary>
/// Bounded TEST UNIT READY loop shared by media detection, burning and erasing. Retries transient conditions —
/// NOT READY with ASC 04h (becoming ready, long operation in progress…) and UNIT ATTENTION with ASC 28h (medium may
/// have changed) or 29h (reset) — every <see cref="RetryDelay"/> for at most <see cref="MaxAttempts"/> attempts
/// (~20 s). Any other error, or a condition that persists, throws <see cref="OpticalException"/>.
/// </summary>
public static class ReadyWaiter
{
    /// <summary>Delay between attempts.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>Maximum TEST UNIT READY attempts (80 × 250 ms ≈ 20 s).</summary>
    public const int MaxAttempts = 80;

    /// <summary>Waits until the drive is ready or reports no medium.</summary>
    public static ReadyState Wait(MmcDevice dev, Action<TimeSpan> delay, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dev);
        ArgumentNullException.ThrowIfNull(delay);

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                dev.TestUnitReady();
                return ReadyState.Ready;
            }
            catch (OpticalException ex) when (ex.Sense is { Asc: 0x3A })
            {
                return ReadyState.NoMedium;
            }
            catch (OpticalException ex) when (IsTransient(ex.Sense) && attempt < MaxAttempts)
            {
                delay(RetryDelay);
            }
        }
    }

    private static bool IsTransient(MmcSense? s) =>
        s is { Key: 2, Asc: 0x04 } or { Key: 6, Asc: 0x28 or 0x29 };
}
