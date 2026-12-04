using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Burn;

/// <summary>Minimal blank of a CD-RW (spec §9.3): ready-wait, then BLANK type 1 under exclusive access, long timeout.</summary>
public sealed class QuickEraser : IDiscEraser
{
    /// <summary>BLANK timeout (minimal blank takes 1–2 minutes; slow drives get a wide margin).</summary>
    public static readonly TimeSpan EraseTimeout = TimeSpan.FromMinutes(20);

    /// <summary>Wait primitive used by the ready-wait; replaceable in tests.</summary>
    public Action<TimeSpan> Delay { get; init; } = Thread.Sleep;

    /// <inheritdoc />
    public void QuickErase(IMmcTransport t, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        ct.ThrowIfCancellationRequested();

        try
        {
            t.AcquireExclusive("MusicBurner");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new BurnException("ExclusiveAccessDenied", ex.Message, (ex as OpticalException)?.Sense, ex);
        }

        try
        {
            var dev = new MmcDevice(t);
            if (ReadyWaiter.Wait(dev, Delay, ct) == ReadyState.NoMedium)
            {
                var sense = new MmcSense(2, 0x3A, 0);
                throw new OpticalException(SenseText.Describe(sense), sense);
            }

            dev.Blank(0x01, EraseTimeout);
        }
        finally
        {
            t.ReleaseExclusive();
        }
    }
}
