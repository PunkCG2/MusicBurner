using System.Buffers.Binary;
using MusicBurner.Optical.Read;

namespace MusicBurner.Optical.Mmc;

/// <summary>Feature 001Eh (CD Read) of GET CONFIGURATION, shared by the verification and the rip.</summary>
internal static class CdReadFeature
{
    /// <summary>Bit of the feature byte that reports C2 error pointers support.</summary>
    public const byte C2Flags = 0x02;

    /// <summary>
    /// GET CONFIGURATION, only feature 001Eh (CD Read): returns descriptor byte 4 (bit 0 CD-Text, bit 1 C2 Flags;
    /// MMC-6 §5.3.20), or null if the drive does not report the feature (any drive error included).
    /// </summary>
    public static byte? Read(MmcDevice dev)
    {
        try
        {
            var r = dev.GetConfiguration(0x001E, requestType: 2, allocation: 64);
            return r.Length >= 8 + 5 && BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(8)) == 0x001E ? r[12] : null;
        }
        catch (OpticalException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="feature"/> reports C2 error pointers and one READ CD sector with its pointers fits the
    /// transfer limit of <paramref name="t"/>.
    /// </summary>
    public static bool SupportsC2(byte? feature, IMmcTransport t) =>
        feature is { } f && (f & C2Flags) != 0
        && t.MaxTransferBytes >= CdAudioReader.AudioBytes + CdAudioReader.C2Bytes;
}
