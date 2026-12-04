namespace MusicBurner.Optical.Mmc;

/// <summary>
/// Builds the Write Parameters mode page 05h (MMC-6 §7.5.4) for a session-at-once audio burn. Shared by the burner
/// and the CD-Text capability probe so both send exactly the same page.
/// </summary>
internal static class WriteParametersPage
{
    /// <summary>
    /// Returns a copy of <paramref name="current"/> (page as read by MODE SENSE) with PS clear, Write Type = SAO (02h),
    /// Test Write and BUFE as requested, LS_V clear, no multi-session/FP/copy, audio track mode 0, data block type 0
    /// (raw 2352), session format 00h, host application code 0, audio pause length 150 and MCN/ISRC (bytes 16–47)
    /// cleared when the page has them. The page length reported by the drive is kept (SPC-4: MODE SELECT must use
    /// the device's page length). Returns null when <paramref name="current"/> is not a usable page 05h.
    /// </summary>
    public static byte[]? Sao(ReadOnlySpan<byte> current, bool testWrite, bool bufe)
    {
        if (current.Length < 9 || (current[0] & 0x3F) != 0x05)
        {
            return null;
        }

        var page = current.ToArray();
        page[0] = 0x05;
        page[2] = (byte)(0x02 | (testWrite ? 0x10 : 0) | (bufe ? 0x40 : 0));
        page[3] = 0x00;
        page[4] = 0x00;
        page[8] = 0x00;

        // Host application code: 0 (not a restricted-use disc).
        page[7] = 0x00;

        // Audio pause length (bytes 14–15) = 150 sectors. cdrecord forces this too: some LG drives report an illegal
        // default.
        if (page.Length >= 16)
        {
            page[14] = 0x00;
            page[15] = 150;
        }

        // Media catalog number (16–31) and ISRC (32–47): clear so no stale MCVAL/TCVAL bit survives. Our MCN and
        // ISRCs travel in the cue sheet.
        if (page.Length >= 48)
        {
            page.AsSpan(16, 32).Clear();
        }

        return page;
    }
}
