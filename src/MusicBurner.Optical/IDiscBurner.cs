using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;

namespace MusicBurner.Optical;

/// <summary>Writes a closed SAO audio disc from a layout, PCM image and optional CD-Text block.</summary>
public interface IDiscBurner
{
    /// <summary>Burns the disc. Throws <see cref="OpticalException"/> on drive errors.</summary>
    void Burn(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
              BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct);
}
