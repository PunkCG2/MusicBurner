using System.Buffers.Binary;

namespace MusicBurner.Optical.Mmc;

/// <summary>
/// Reads medium kind, state, capacity, write speeds and SAO/CD-Text capabilities (spec §9.1, §6.4):
/// TEST UNIT READY → GET CONFIGURATION (current profile, feature 002Eh) → READ DISC INFORMATION → READ ATIP →
/// GET PERFORMANCE (fallback: page 2Ah).
/// </summary>
public sealed class MediaInfoProvider : IMediaInfoProvider
{
    /// <summary>1× CD speed in kB/s (75 sectors × 2352 bytes).</summary>
    public const double KBpsPerX = 176.4;

    private static readonly MediaInfo NoMedia = new(MediaKind.None, MediaState.None, 0, 0, [], false, false, false);

    /// <inheritdoc />
    public MediaInfo Query(IMmcTransport t)
    {
        var dev = new MmcDevice(t);
        if (!WaitReady(dev))
        {
            return NoMedia;
        }

        var config = dev.GetConfiguration(0x0000);
        var profile = config.Length >= 8 ? BinaryPrimitives.ReadUInt16BigEndian(config.AsSpan(6)) : (ushort)0;
        var kind = profile switch
        {
            0x0000 => MediaKind.None,
            0x0009 => MediaKind.CdR,
            0x000A => MediaKind.CdRw,
            _ => MediaKind.Other,
        };
        if (kind == MediaKind.None)
        {
            return NoMedia;
        }

        // CD Mastering (SAO/Raw) feature 002Eh, byte 4: BUF(6) SAO(5) RawMS(4) Raw(3) TestWrite(2) CD-RW(1) R-W(0).
        var mastering = FindFeature(config, 0x002E);
        var flags = mastering.Length > 4 ? mastering[4] : (byte)0;
        var sao = (flags & 0x20) != 0;
        var rw = (flags & 0x01) != 0;

        var di = dev.ReadDiscInformation();
        var state = di.Length > 2
            ? (di[2] & 0x03) switch
            {
                0 => MediaState.Blank,
                1 => MediaState.Appendable,
                _ => MediaState.Closed,
            }
            : MediaState.None;

        // Disc information bytes 16–19 / 20–23: last session lead-in start and last possible lead-out start
        // (MSF in bytes 17–19 and 21–23 for CD).
        // FFh fields mean "not applicable" (complete discs).
        long leadIn = di.Length >= 20 && di[17] != 0xFF ? Msf.ToLba(di[17], di[18], di[19]) : 0;
        long leadOut = di.Length >= 24 && di[21] != 0xFF ? Msf.ToLba(di[21], di[22], di[23]) : 0;

        // ATIP (bytes 8–10 = lead-in start, 12–14 = last possible lead-out start) is authoritative for blank media.
        try
        {
            var atip = dev.ReadAtip();
            if (atip.Length >= 15 && atip[8] != 0)
            {
                leadIn = Msf.ToLba(atip[8], atip[9], atip[10]);
                if (leadOut <= 0)
                {
                    leadOut = Msf.ToLba(atip[12], atip[13], atip[14]);
                }
            }
        }
        catch (OpticalException)
        {
            // Pressed or closed media may have no readable ATIP; keep the disc information values.
        }

        var speeds = dev.GetWriteSpeeds()
            .Select(k => (int)Math.Round(k / KBpsPerX, MidpointRounding.AwayFromZero))
            .Where(x => x > 0)
            .Distinct()
            .OrderDescending()
            .ToList();

        return new MediaInfo(kind, state, leadIn, leadOut, speeds,
                             CdTextCapable: sao && rw,
                             TestWriteCapable: (flags & 0x04) != 0,
                             BufeCapable: (flags & 0x40) != 0);
    }

    /// <summary>Returns the feature descriptor (header included) of <paramref name="code"/>, or empty.</summary>
    public static ReadOnlySpan<byte> FindFeature(ReadOnlySpan<byte> config, ushort code)
    {
        if (config.Length < 8)
        {
            return [];
        }

        var end = (int)Math.Min(config.Length, (long)BinaryPrimitives.ReadUInt32BigEndian(config) + 4);
        for (var o = 8; o + 4 <= end;)
        {
            var len = 4 + config[o + 3];
            if (BinaryPrimitives.ReadUInt16BigEndian(config[o..]) == code)
            {
                return config.Slice(o, Math.Min(len, end - o));
            }

            o += len;
        }

        return [];
    }

    // TEST UNIT READY: medium absent (ASC 3Ah) → false; UNIT ATTENTION (e.g. 28h medium changed) is retried.
    private static bool WaitReady(MmcDevice dev)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                dev.TestUnitReady();
                return true;
            }
            catch (OpticalException ex) when (ex.Sense is { Asc: 0x3A })
            {
                return false;
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 6 } && attempt < 3)
            {
                // Retry after unit attention.
            }
        }
    }
}
