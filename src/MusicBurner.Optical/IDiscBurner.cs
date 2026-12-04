using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;

namespace MusicBurner.Optical;

/// <summary>Writes a closed SAO audio disc from a layout, PCM image and optional CD-Text block.</summary>
public interface IDiscBurner
{
    /// <summary>
    /// Burns the disc. Throws <see cref="OpticalException"/> on drive errors. A simulation
    /// (<see cref="BurnOptions.TestWrite"/>) ends with <see cref="BurnPhase.SimulationNeedsReload"/> instead of
    /// <see cref="BurnPhase.Done"/>: the caller must reload the disc before judging whether it stayed blank.
    /// </summary>
    void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
              BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct);
}
