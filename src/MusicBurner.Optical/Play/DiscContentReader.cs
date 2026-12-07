using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Play;

/// <summary>Reads what playback needs from a loaded disc: the TOC and the CD-Text.</summary>
public static class DiscContentReader
{
    /// <summary>
    /// READ TOC format 0 from track 1, parsed with <see cref="DiscToc.Parse"/>. Drive errors propagate as
    /// <see cref="OpticalException"/>.
    /// </summary>
    public static DiscToc ReadToc(MmcDevice dev)
    {
        ArgumentNullException.ThrowIfNull(dev);
        return DiscToc.Parse(dev.ReadToc(0, 1));
    }

    /// <summary>
    /// CD-Text of block 0 (key track 0 = disc). READ TOC format 5 (timeout <see cref="DiscVerifier.CdTextReadTimeout"/>)
    /// up to <paramref name="reads"/> times; the packs of all reads are merged (<see cref="CdTextPackMerger"/>: per
    /// sequence number the first usable pack), so a pack read with a bad CRC once is recovered from another read. Reads
    /// stop as soon as one adds no new valid sequence number. A drive error (any <see cref="OpticalException"/> other
    /// than a lost disc) or an empty reply ends the reads; with nothing merged yet the result is empty.
    /// </summary>
    /// <exception cref="MediumLostException">The disc was removed or changed (02/3Ah, 06/28h, 06/29h).</exception>
    public static IReadOnlyDictionary<(CdTextField, int track), string> ReadCdText(MmcDevice dev, int reads = 3,
                                                                                   CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dev);
        var merger = new CdTextPackMerger();
        for (var attempt = 0; attempt < reads; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!ReadCdTextOnce(dev, merger))
            {
                break;
            }
        }

        return merger.ValidSequences.Count == 0 ? new Dictionary<(CdTextField, int), string>() : merger.Decode();
    }

    /// <summary>
    /// One READ TOC format 5 of <see cref="ReadCdText"/>, merged into <paramref name="merger"/>. Returns true when the
    /// read added a new valid sequence number (another read may recover more); false when it added none, the reply was
    /// empty or the drive failed (any <see cref="OpticalException"/> other than a lost disc): reading more is pointless.
    /// </summary>
    /// <exception cref="MediumLostException">The disc was removed or changed (02/3Ah, 06/28h, 06/29h).</exception>
    public static bool ReadCdTextOnce(MmcDevice dev, CdTextPackMerger merger)
    {
        ArgumentNullException.ThrowIfNull(dev);
        ArgumentNullException.ThrowIfNull(merger);
        byte[] reply;
        try
        {
            reply = dev.ReadToc(5, 0, DiscVerifier.CdTextReadTimeout);
        }
        catch (OpticalException ex)
        {
            if (MediumLostException.From(ex.Sense, "READ TOC format 5") is { } lost)
            {
                throw lost;
            }

            return false; // the drive cannot read CD-Text (ILLEGAL REQUEST, timeout…)
        }

        var packs = CdTextPackMerger.Format5Packs(reply);
        if (packs.Length < CdTextEncoder.PackSize)
        {
            return false;
        }

        var before = merger.ValidSequences.Count;
        merger.Add(packs);
        return merger.ValidSequences.Count != before;
    }
}
