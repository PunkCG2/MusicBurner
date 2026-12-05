using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;

namespace MusicBurner.App.Fakes;

/// <summary>Demo verifier: reports progress over <see cref="Duration"/> and a clean result for every track.</summary>
public sealed class FakeVerifier : IDiscVerifier
{
    /// <summary>Total simulated time.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Number of differing sectors reported for track 1 (0 = clean disc).</summary>
    public int FailingSectors { get; init; }

    /// <inheritdoc />
    public VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                               IProgress<BurnProgress> p, VerifyMode mode, CancellationToken ct)
    {
        FakeBurner.Simulate(Duration, BurnPhase.Verifying, p, ct);
        var tracks = layout.Tracks
            .Select(tr => new TrackVerify(tr.Number, tr.Number != 1 || FailingSectors == 0,
                                          tr.Number == 1 ? FailingSectors : 0, 0, 0))
            .ToList();
        var total = layout.Tracks.Sum(tr => tr.EndLba - Math.Max(0, tr.Index0Lba));
        return new VerifyReport(true, cdText is null ? CdTextVerify.Absent : CdTextVerify.Ok, tracks, 0)
        {
            Mode = mode,
            TotalSectors = total,
            SampledSectors = mode == VerifyMode.Quick ? total / 5 : total,
        };
    }
}
