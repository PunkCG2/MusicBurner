namespace MusicBurner.Core.Rip;

/// <summary>Output format of a rip: one format per rip (CD rip spec §5.4).</summary>
public enum RipFormat
{
    Flac,
    Mp3,
}

/// <summary>LAME rate control for MP3 rips.</summary>
public enum Mp3Mode
{
    /// <summary>Variable bit rate, quality V0 (best) to V9.</summary>
    Vbr,

    /// <summary>Constant bit rate, one of <see cref="EncodeSettings.CbrBitrates"/>.</summary>
    Cbr,
}

/// <summary>Format and quality of a rip (CD rip spec §5.4, §6.3).</summary>
/// <param name="Format">FLAC or MP3.</param>
/// <param name="FlacLevel">FLAC compression level 0–8 (all lossless; only size and speed change).</param>
/// <param name="Mp3Mode">VBR or CBR.</param>
/// <param name="Mp3VbrQuality">LAME VBR quality V0–V9 (0 is best).</param>
/// <param name="Mp3CbrKbps">CBR bit rate in kbit/s, one of <see cref="CbrBitrates"/>.</param>
public sealed record EncodeSettings(
    RipFormat Format,
    int FlacLevel = 8,
    Mp3Mode Mp3Mode = Mp3Mode.Vbr,
    int Mp3VbrQuality = 0,
    int Mp3CbrKbps = 320)
{
    /// <summary>Bytes per CD-DA sector (588 stereo 16-bit frames).</summary>
    private const long BytesPerSector = 2352;

    /// <summary>CD-DA sectors per second.</summary>
    private const long SectorsPerSecond = 75;

    /// <summary>Average bit rate (kbit/s) of LAME VBR V0..V9, used only for size estimates.</summary>
    private static readonly int[] VbrAverageKbps = [245, 225, 190, 175, 165, 130, 115, 100, 85, 65];

    /// <summary>Allowed constant bit rates in kbit/s.</summary>
    public static IReadOnlyList<int> CbrBitrates { get; } = [128, 160, 192, 224, 256, 320];

    /// <summary>File extension including the dot.</summary>
    public string Extension => Format == RipFormat.Flac ? ".flac" : ".mp3";

    /// <summary>Returns this instance if every quality value is in range.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A quality value is out of range.</exception>
    public EncodeSettings Validated()
    {
        if (!Enum.IsDefined(Format))
        {
            throw new ArgumentOutOfRangeException(nameof(Format), Format, "Unknown rip format.");
        }

        if (!Enum.IsDefined(Mp3Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mp3Mode), Mp3Mode, "Unknown MP3 mode.");
        }

        if (FlacLevel is < 0 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(FlacLevel), FlacLevel, "FLAC compression level must be 0 to 8.");
        }

        if (Mp3VbrQuality is < 0 or > 9)
        {
            throw new ArgumentOutOfRangeException(nameof(Mp3VbrQuality), Mp3VbrQuality, "MP3 VBR quality must be V0 to V9.");
        }

        if (!CbrBitrates.Contains(Mp3CbrKbps))
        {
            throw new ArgumentOutOfRangeException(nameof(Mp3CbrKbps), Mp3CbrKbps,
                $"MP3 CBR bit rate must be one of {string.Join(", ", CbrBitrates)} kbit/s.");
        }

        return this;
    }

    /// <summary>
    /// Approximate output size for <paramref name="sectors"/> CD-DA sectors: FLAC 60 % of the PCM size,
    /// MP3 the (average) bit rate times the duration.
    /// </summary>
    public long EstimateBytes(long sectors)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sectors);
        if (Format == RipFormat.Flac)
        {
            return sectors * BytesPerSector * 6 / 10;
        }

        long kbps = Mp3Mode == Mp3Mode.Cbr ? Mp3CbrKbps : VbrAverageKbps[Math.Clamp(Mp3VbrQuality, 0, 9)];

        // kbit/s × (sectors / 75) s / 8 × 1000, in integers.
        return kbps * 1000 * sectors / (SectorsPerSecond * 8);
    }
}
