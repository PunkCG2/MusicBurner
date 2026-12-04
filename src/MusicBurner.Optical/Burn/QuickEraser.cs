using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Burn;

/// <summary>Minimal blank of a CD-RW (spec §9.3): BLANK type 1 under exclusive access, long timeout.</summary>
public sealed class QuickEraser : IDiscEraser
{
    /// <summary>BLANK timeout (minimal blank takes 1–2 minutes; slow drives get a wide margin).</summary>
    public static readonly TimeSpan EraseTimeout = TimeSpan.FromMinutes(20);

    /// <inheritdoc />
    public void QuickErase(IMmcTransport t, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        ct.ThrowIfCancellationRequested();

        t.AcquireExclusive("MusicBurner");
        try
        {
            new MmcDevice(t).Blank(0x01, EraseTimeout);
        }
        finally
        {
            t.ReleaseExclusive();
        }
    }
}
