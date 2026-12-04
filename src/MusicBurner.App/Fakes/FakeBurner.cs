using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Optical;

namespace MusicBurner.App.Fakes;

/// <summary>Demo burner: reports progress through every phase over <see cref="Duration"/>; writes nothing.</summary>
public sealed class FakeBurner : IDiscBurner
{
    /// <summary>Total simulated time.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(8);

    /// <inheritdoc />
    public void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                     BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct)
    {
        Simulate(Duration * 0.1, BurnPhase.Preparing, p, ct);
        Simulate(Duration * 0.1, BurnPhase.LeadIn, p, ct);
        Simulate(Duration * 0.7, BurnPhase.Program, p, ct);
        Simulate(Duration * 0.1, BurnPhase.Finalizing, p, ct);
        p.Report(new BurnProgress(o.TestWrite ? BurnPhase.SimulationNeedsReload : BurnPhase.Done, 1));
    }

    internal static void Simulate(TimeSpan span, BurnPhase phase, IProgress<BurnProgress> p, CancellationToken ct)
    {
        const int steps = 20;
        for (var i = 0; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            p.Report(new BurnProgress(phase, (double)i / steps));
            if (i < steps) Thread.Sleep(span / steps);
        }
    }
}
