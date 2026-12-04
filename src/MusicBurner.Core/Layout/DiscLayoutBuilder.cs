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
                Isrc: RedBookCodes.ToIsrc(t.Own.TryGetValue(CdTextField.Isrc, out var isrc) ? isrc : null)));

            index0Sector = endSector;
            index1Sector = nextIndex1Sector;
        }

        var leadOut = n == 0 ? 0 : tracks[^1].EndLba;
        // Invalid codes are not burned; a 12-digit UPC-A becomes its 13-digit EAN form (the MCN is 13 digits).
        var mcn = RedBookCodes.ToMcn(p.Disc.Values.TryGetValue(CdTextField.UpcEan, out var upc) ? upc : null);
        return new DiscLayout(tracks, leadOut, mcn);
    }

    private static long CeilSectors(long frames) => (frames + FramesPerSector - 1) / FramesPerSector;
}

/// <summary>
/// Format rules for the Red Book codes (ISRC per track, UPC/EAN = MCN per disc). Invalid codes are not burned:
/// <see cref="DiscLayoutBuilder"/> and <see cref="CdText.CdTextEncoder"/> drop them (the UI keeps warning).
/// </summary>
public static class RedBookCodes
{
    /// <summary>
    /// ISRC <c>CC-XXX-YY-NNNNN</c>: hyphens and white space are removed and letters upper-cased; valid if the result is
    /// 12 characters (2 letters, 3 letters/digits, 7 digits).
    /// </summary>
    /// <returns>True with the 12-character form.</returns>
    public static bool TryNormalizeIsrc(string? value, out string normalized)
    {
        normalized = Strip(value).ToUpperInvariant();
        if (normalized.Length != 12)
        {
            return false;
        }

        for (var i = 0; i < 12; i++)
        {
            var c = normalized[i];
            var ok = i switch
            {
                < 2 => char.IsAsciiLetterUpper(c),
                < 5 => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c),
                _ => char.IsAsciiDigit(c),
            };
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>UPC/EAN: 12 (UPC-A) or 13 (EAN-13) digits once hyphens and white space are removed.</summary>
    /// <returns>True with the digits-only form (length unchanged).</returns>
    public static bool TryNormalizeUpc(string? value, out string normalized)
    {
        normalized = Strip(value);
        return normalized.Length is 12 or 13 && normalized.All(char.IsAsciiDigit);
    }

    /// <summary>The 13-digit MCN of a valid UPC/EAN (UPC-A gets a leading "0", its EAN-13 form), else null.</summary>
    public static string? ToMcn(string? value) =>
        TryNormalizeUpc(value, out var digits) ? (digits.Length == 12 ? "0" + digits : digits) : null;

    /// <summary>The 12-character ISRC if valid, else null.</summary>
    public static string? ToIsrc(string? value) => TryNormalizeIsrc(value, out var isrc) ? isrc : null;

    private static string Strip(string? value) =>
        new((value ?? string.Empty).Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray());
}
