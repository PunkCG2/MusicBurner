using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;

namespace MusicBurner.Optical;

/// <summary>Reads back a burned disc and compares it with the source layout/image/CD-Text.</summary>
public interface IDiscVerifier
{
    /// <summary>Verifies the disc and returns a report.</summary>
    VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image,
                        CdTextBlock? cdText, IProgress<BurnProgress> p, CancellationToken ct);
}
