using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MusicBurner.Core.Metadata;

/// <summary>
/// MusicBrainz Disc ID from a CD's table of contents (rip design §6.4), as described in
/// https://musicbrainz.org/doc/Disc_ID_Calculation. Inputs are LBAs as read from the TOC; the
/// 150-sector lead-in (2 s pregap) is added here, so the hashed values are the page's "offsets".
/// For a CD-Extra the caller passes only the audio tracks, with <c>lastTrack</c> = last audio track
/// and <c>leadOutLba</c> = start LBA of the data track minus 11 400.
/// </summary>
public static class DiscId
{
    private const int LeadIn = 150;
    private const int MaxTracks = 99;

    /// <summary>
    /// The 28-character Disc ID: SHA-1 over upper-case hex ASCII of the first track ("%02X"), the
    /// last track ("%02X"), and 100 offsets ("%08X": lead-out, then tracks 1 to 99 indexed by track
    /// number, 0 for absent tracks), Base64-encoded with '+' to '.', '/' to '_' and '=' to '-'.
    /// </summary>
    /// <param name="trackStartLbas">Start LBA of each track from <paramref name="firstTrack"/> to <paramref name="lastTrack"/>, in order.</param>
    public static string Compute(int firstTrack, int lastTrack, long leadOutLba, IReadOnlyList<long> trackStartLbas)
    {
        Validate(firstTrack, lastTrack, leadOutLba, trackStartLbas);

        var sb = new StringBuilder(2 + 2 + (8 * (MaxTracks + 1)));
        sb.Append(firstTrack.ToString("X2", CultureInfo.InvariantCulture));
        sb.Append(lastTrack.ToString("X2", CultureInfo.InvariantCulture));
        sb.Append((leadOutLba + LeadIn).ToString("X8", CultureInfo.InvariantCulture));
        for (var track = 1; track <= MaxTracks; track++)
        {
            var offset = track >= firstTrack && track <= lastTrack ? trackStartLbas[track - firstTrack] + LeadIn : 0;
            sb.Append(offset.ToString("X8", CultureInfo.InvariantCulture));
        }

        // SHA-1 is mandated by the MusicBrainz Disc ID format; it is an identifier, not a security measure.
#pragma warning disable CA5350
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(sb.ToString()));
#pragma warning restore CA5350
        return Convert.ToBase64String(hash).Replace('+', '.').Replace('/', '_').Replace('=', '-');
    }

    /// <summary>
    /// The "toc" query value for the MusicBrainz web service: "first+last+leadout+offset1+…", offsets
    /// with the 150-sector lead-in added (e.g. "1+6+95462+150+15363+…").
    /// </summary>
    public static string TocQuery(int firstTrack, int lastTrack, long leadOutLba, IReadOnlyList<long> trackStartLbas)
    {
        Validate(firstTrack, lastTrack, leadOutLba, trackStartLbas);

        var parts = new List<string>(3 + trackStartLbas.Count)
        {
            firstTrack.ToString(CultureInfo.InvariantCulture),
            lastTrack.ToString(CultureInfo.InvariantCulture),
            (leadOutLba + LeadIn).ToString(CultureInfo.InvariantCulture),
        };
        foreach (var lba in trackStartLbas)
        {
            parts.Add((lba + LeadIn).ToString(CultureInfo.InvariantCulture));
        }
        return string.Join('+', parts);
    }

    private static void Validate(int firstTrack, int lastTrack, long leadOutLba, IReadOnlyList<long> trackStartLbas)
    {
        ArgumentNullException.ThrowIfNull(trackStartLbas);
        ArgumentOutOfRangeException.ThrowIfLessThan(firstTrack, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lastTrack, MaxTracks);
        ArgumentOutOfRangeException.ThrowIfLessThan(lastTrack, firstTrack);
        ArgumentOutOfRangeException.ThrowIfNegative(leadOutLba);
        if (trackStartLbas.Count != lastTrack - firstTrack + 1)
        {
            throw new ArgumentException(
                $"Expected {lastTrack - firstTrack + 1} track start LBAs for tracks {firstTrack}-{lastTrack}, got {trackStartLbas.Count}.",
                nameof(trackStartLbas));
        }
        foreach (var lba in trackStartLbas)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(lba, nameof(trackStartLbas));
        }
    }
}
