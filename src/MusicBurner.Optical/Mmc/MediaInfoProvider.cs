using System.Buffers.Binary;

namespace MusicBurner.Optical.Mmc;

/// <summary>
/// Reads medium kind, state, capacity, write speeds and SAO/CD-Text capabilities (spec §9.1, §6.4):
/// TEST UNIT READY (bounded wait) → GET CONFIGURATION (current profile, feature 002Eh) → READ DISC INFORMATION →
/// READ ATIP → GET PERFORMANCE (fallback: page 2Ah) → MODE SELECT probe of page 05h (SAO) on blank CD-R/RW.
/// <para>
/// <see cref="Query"/> must not be called while a burn or erase holds the drive: the probe issues MODE SELECT, which
/// would change the write parameters of a running burn. The app's drive monitor suspends polling during burn/erase.
/// The probe result is cached per medium (profile, disc status, disc information addresses and ATIP), so polling the
/// same blank disc never re-sends MODE SELECT. Reuse one instance per drive to benefit from the cache.
/// </para>
/// </summary>
/// <param name="probeCdText">False skips the MODE SELECT probe entirely (CdTextCapable is then always false).</param>
public sealed class MediaInfoProvider(bool probeCdText = true) : IMediaInfoProvider
{
    private const int MaxCachedProbes = 64;
    private const ushort CdRomProfile = 0x0008;
    private readonly Dictionary<string, bool> _probeCache = new(StringComparer.Ordinal);
    private readonly Lock _probeLock = new();

    /// <summary>1× CD speed in kB/s (75 sectors × 2352 bytes).</summary>
    public const double KBpsPerX = 176.4;

    private static readonly MediaInfo NoMedia = new(MediaKind.None, MediaState.None, 0, 0, [], false, false, false);

    /// <summary>Wait primitive used by the ready-wait; replaceable in tests.</summary>
    public Action<TimeSpan> Delay { get; init; } = Thread.Sleep;

    /// <inheritdoc />
    public MediaInfo Query(IMmcTransport t)
    {
        var dev = new MmcDevice(t);
        if (ReadyWaiter.Wait(dev, Delay) == ReadyState.NoMedium)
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
        var testWrite = (flags & 0x04) != 0;
        var bufe = (flags & 0x40) != 0;

        var di = dev.ReadDiscInformation();
        var state = di.Length > 2
            ? (di[2] & 0x03) switch
            {
                0 => MediaState.Blank,
                1 => MediaState.Appendable,
                _ => MediaState.Closed,
            }
            : MediaState.None;

        if (profile == CdRomProfile && AudioTocLeadOut(dev) is { } romToc)
        {
            // CD-ROM profile with audio tracks: a pressed CD or a finalized CD-R the drive reports as CD-ROM (GU90N).
            // It is closed whatever the disc information says, and nothing on it can be written.
            return new MediaInfo(MediaKind.CdRom, MediaState.Closed, 0, 0, [], false, testWrite, bufe, romToc);
        }

        if (kind == MediaKind.Other)
        {
            // Not a CD: MSF addresses, ATIP and ×-speeds (176.4 kB/s) do not apply, and the app cannot burn it.
            return new MediaInfo(kind, state, 0, 0, [], false, testWrite, bufe);
        }

        // A written CD-R/RW: its audio TOC length is shown on the LCD (closed disc). Blank media have no TOC.
        var tocLeadOut = state is MediaState.Appendable or MediaState.Closed ? AudioTocLeadOut(dev) ?? 0 : 0;

        // Disc information bytes 16–19 / 20–23: last session lead-in start and last possible lead-out start
        // (MSF in bytes 17–19 and 21–23 for CD). FFh fields mean "not applicable" (complete discs).
        long leadIn = di.Length >= 20 && di[17] != 0xFF ? Msf.ToLba(di[17], di[18], di[19]) : 0;
        long leadOut = di.Length >= 24 && di[21] != 0xFF ? Msf.ToLba(di[21], di[22], di[23], leadInWrap: false) : 0;

        // ATIP (bytes 8–10 = lead-in start, 12–14 = last possible lead-out start) is authoritative for blank media.
        byte[] atip = [];
        try
        {
            atip = dev.ReadAtip();
            if (atip.Length >= 15 && atip[8] != 0)
            {
                leadIn = Msf.ToLba(atip[8], atip[9], atip[10]);
                if (leadOut <= 0)
                {
                    leadOut = Msf.ToLba(atip[12], atip[13], atip[14], leadInWrap: false);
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

        // §9.1: CD-Text needs SAO and R-W in 002Eh AND a write parameters page that accepts SAO. Probing changes the
        // drive's page 05h, so only do it on blank media, which is what a burn needs anyway.
        var cdText = sao && rw && state == MediaState.Blank && probeCdText && CachedProbe(dev, profile, di, atip);

        return new MediaInfo(kind, state, leadIn, leadOut, speeds, cdText, testWrite, bufe, tocLeadOut);
    }

    /// <summary>
    /// READ TOC format 0 (LBA): the lead-out start when the TOC lists at least one audio track (control bit 2 clear),
    /// else null (no readable TOC, malformed, or data tracks only). Descriptors: byte 1 = ADR/control, byte 2 = track
    /// number (AAh = lead-out), bytes 4–7 = start LBA.
    /// </summary>
    private static long? AudioTocLeadOut(MmcDevice dev)
    {
        byte[] toc;
        try
        {
            toc = dev.ReadToc(0, 0);
        }
        catch (OpticalException)
        {
            return null;
        }

        if (toc.Length < 4)
        {
            return null;
        }

        var end = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(toc) + 2, toc.Length);
        var audio = false;
        long? leadOut = null;
        for (var o = 4; o + 8 <= end; o += 8)
        {
            var track = toc[o + 2];
            if (track == 0xAA)
            {
                leadOut = BinaryPrimitives.ReadInt32BigEndian(toc.AsSpan(o + 4));
            }
            else if (track is >= 1 and <= 99 && (toc[o + 1] & 0x04) == 0)
            {
                audio = true;
            }
        }

        return audio && leadOut > 0 ? leadOut : null;
    }

    /// <summary>
    /// MODE SELECT probe: reads page 05h and selects the same SAO page the burner sends (Test Write and BUFE off),
    /// then restores the original page (in a finally, best effort). Not accepted when the drive rejects it (e.g.
    /// 05/26/00 INVALID FIELD IN PARAMETER LIST), lacks page 05h, or answers RECOVERED ERROR with ASC 37h
    /// (ROUNDED PARAMETER: it changed the requested values).
    /// </summary>
    public static bool ProbeSao(MmcDevice dev)
    {
        ArgumentNullException.ThrowIfNull(dev);
        byte[] original;
        try
        {
            original = dev.ModeSense(0x05);
        }
        catch (OpticalException)
        {
            return false;
        }

        if (WriteParametersPage.Sao(original, testWrite: false, bufe: false) is not { } probe)
        {
            return false;
        }

        var mayHaveChanged = true;
        try
        {
            dev.ModeSelect(probe);
            return dev.LastRecovered is not { Asc: 0x37 };
        }
        catch (OpticalException)
        {
            // CHECK CONDITION: the drive rejected the page and kept its current parameters.
            mayHaveChanged = false;
            return false;
        }
        finally
        {
            if (mayHaveChanged)
            {
                try
                {
                    dev.ModeSelect(original);
                }
                catch (Exception)
                {
                    // Best effort: the burner selects the page it needs before writing anyway.
                }
            }
        }
    }

    private bool CachedProbe(MmcDevice dev, ushort profile, byte[] di, byte[] atip)
    {
        // Medium identity: profile, disc status byte, disc information addresses (bytes 16+) and the raw ATIP.
        var status = di.Length > 2 ? di[2] : (byte)0xFF;
        var addresses = di.Length > 16 ? Convert.ToHexString(di.AsSpan(16)) : string.Empty;
        var key = $"{profile:X4}|{status:X2}|{addresses}|{Convert.ToHexString(atip)}";
        lock (_probeLock)
        {
            if (_probeCache.TryGetValue(key, out var known))
            {
                return known;
            }
        }

        var result = ProbeSao(dev);
        lock (_probeLock)
        {
            if (_probeCache.Count >= MaxCachedProbes)
            {
                _probeCache.Clear();
            }

            _probeCache[key] = result;
        }

        return result;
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
}
