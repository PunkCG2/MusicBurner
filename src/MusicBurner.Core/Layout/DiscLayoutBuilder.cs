using MusicBurner.Core.Model;

namespace MusicBurner.Core.Layout;

/// <summary>Computes the Red Book <see cref="DiscLayout"/> of a <see cref="BurnProject"/> (spec §9.2).</summary>
public static class DiscLayoutBuilder
{
    /// <summary>Frames (samples per channel) per CD sector.</summary>
    public const int FramesPerSector = 588;

    /// <summary>Mandatory track 1 pregap, in sectors.</summary>
    public const int Track1PregapSectors = 150;

    /// <summary>Builds the layout. The PCM image starts at LBA −150; track 1's audio starts after the initial silence.
    /// A boundary without pause is rounded to the nearest sector (min 1 sector per track) with the remainder carried;
    /// a boundary followed by a pause is padded up to a whole sector. The last track is padded up to a whole sector.</summary>
    public static DiscLayout Build(BurnProject p)
    {
        ArgumentNullException.ThrowIfNull(p);

        var n = p.Tracks.Count;
        var tracks = new List<TrackLayout>(n);

        // Positions are measured from the start of the PCM image (LBA −150).
        long index0Sector = 0;
        long index1Sector = Track1PregapSectors;
        long posFrames = (Track1PregapSectors + (long)p.InitialSilenceSectors) * FramesPerSector;

        for (var i = 0; i < n; i++)
        {
            var t = p.Tracks[i];
            var audioOffset = posFrames;
            posFrames += t.SourceFrames;

            long endSector;
            long nextIndex1Sector;
            var nextPause = i + 1 < n ? p.Tracks[i + 1].PauseBeforeSectors : 0;

            if (i + 1 == n)
            {
                endSector = Math.Max(CeilSectors(posFrames), index1Sector + 1);
                nextIndex1Sector = endSector;
            }
            else if (nextPause > 0)
            {
                endSector = Math.Max(CeilSectors(posFrames), index1Sector + 1);
                nextIndex1Sector = endSector + nextPause;
                posFrames = nextIndex1Sector * FramesPerSector;
            }
            else
            {
                var rounded = (long)Math.Round((double)posFrames / FramesPerSector, MidpointRounding.AwayFromZero);
                endSector = Math.Max(rounded, index1Sector + 1);
                nextIndex1Sector = endSector;
            }

            tracks.Add(new TrackLayout(
                Number: i + 1,
                Index0Lba: index0Sector - Track1PregapSectors,
                Index1Lba: index1Sector - Track1PregapSectors,
                EndLba: endSector - Track1PregapSectors,
                AudioFrameOffset: audioOffset,
                Isrc: NullIfEmpty(t.Own.TryGetValue(CdTextField.Isrc, out var isrc) ? isrc : null)));

            index0Sector = endSector;
            index1Sector = nextIndex1Sector;
        }

        var leadOut = n == 0 ? 0 : tracks[^1].EndLba;
        var mcn = NullIfEmpty(p.Disc.Values.TryGetValue(CdTextField.UpcEan, out var upc) ? upc : null);
        return new DiscLayout(tracks, leadOut, mcn);
    }

    private static long CeilSectors(long frames) => (frames + FramesPerSector - 1) / FramesPerSector;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
