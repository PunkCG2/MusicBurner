using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;

namespace MusicBurner.Optical;

/// <summary>Reads back a burned disc and compares it with the source layout/image/CD-Text.</summary>
public interface IDiscVerifier
{
    /// <summary>
    /// Verifies the disc and returns a report. <paramref name="mode"/> chooses between comparing every sector
    /// (<see cref="VerifyMode.Full"/>) and a sampling of each track (<see cref="VerifyMode.Quick"/>); the TOC and
    /// CD-Text checks are the same in both.
    /// </summary>
    VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image, CdTextBlock? cdText,
                        IProgress<BurnProgress> p, VerifyMode mode, CancellationToken ct);
}
