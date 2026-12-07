using System.Globalization;
using System.Text;
using MusicBurner.Core.Rip;

namespace MusicBurner.Optical.Rip;

/// <summary>
/// Text of the rip log (CD rip design §6.6): invariant culture, in English (the log is technical). A header (dates,
/// app version, drive and firmware, read offset, C2, format and quality, destination, Disc ID, name source), one line
/// per track of the job (LBA range, verdict, rereads, suspect LBAs, CRC32 of the audio, file) and a summary with the
/// outcome.
/// </summary>
public static class RipLog
{
    private const string Rule = "------------------------------------------------------------";

    /// <summary>Formats the log of <paramref name="job"/>.</summary>
    /// <param name="job">The rip.</param>
    /// <param name="results">Results of the tracks finished; the job's other tracks are listed as not ripped.</param>
    /// <param name="outcome">How the rip ended.</param>
    /// <param name="start">Local start time.</param>
    /// <param name="end">Local end time.</param>
    /// <param name="c2">Whether READ CD used C2 error pointers (feature 001Eh); null when not known (shown as unknown).</param>
    /// <param name="error">Error of a failed or lost-disc rip, shown with the outcome.</param>
    public static string Format(RipJob job, IReadOnlyList<RipTrackResult> results, RipOutcome outcome, DateTime start,
                                DateTime end, bool? c2 = null, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(results);
        var h = job.Header;
        var sb = new StringBuilder();
        sb.AppendLine("MusicBurner rip log");
        sb.AppendLine(Rule);
        Field(sb, "Started", Date(start));
        Field(sb, "Finished", $"{Date(end)} ({Duration(end - start)})");
        Field(sb, "App version", h.AppVersion);
        Field(sb, "Drive", h.Drive);
        Field(sb, "Firmware", h.Firmware);
        Field(sb, "Read offset", job.OffsetSamples.ToString("+0;-0;0", CultureInfo.InvariantCulture) + " samples");
        Field(sb, "C2 error pointers", c2 switch { true => "yes", false => "no", null => "unknown" });
        Field(sb, "Format", Quality(job.Encode));
        Field(sb, "Destination", h.Destination);
        Field(sb, "Disc ID", h.DiscId);
        Field(sb, "Names from", string.IsNullOrWhiteSpace(h.ReleaseId) ? h.NameSource : $"{h.NameSource} (release {h.ReleaseId})");
        sb.AppendLine(Rule);

        var byTrack = new Dictionary<int, RipTrackResult>();
        foreach (var r in results)
        {
            byTrack[r.Track] = r;
        }

        foreach (var t in job.Tracks)
        {
            sb.AppendLine(TrackLine(t, byTrack.GetValueOrDefault(t.Track.Number)));
        }

        sb.AppendLine(Rule);
        var ripped = job.Tracks.Select(t => byTrack.GetValueOrDefault(t.Track.Number)).OfType<RipTrackResult>().ToList();
        var matched = ripped.Count(r => !r.Suspect);
        var suspect = ripped.Count - matched;
        var notRipped = job.Tracks.Count - ripped.Count;
        string summary;
        if (notRipped == 0 && suspect == 0)
        {
            summary = I($"{matched}/{job.Tracks.Count} matched");
        }
        else
        {
            summary = I($"{matched} matched, {suspect} suspect") + (notRipped > 0 ? I($", {notRipped} not ripped") : "");
        }

        sb.AppendLine("Summary: " + summary);
        sb.AppendLine("Outcome: " + outcome switch
        {
            RipOutcome.Completed => "Completed",
            RipOutcome.Cancelled => "Cancelled by the user",
            RipOutcome.DiscLost => "Disc lost (removed or changed during the rip)" + (error is null ? "" : ": " + error),
            _ => "Failed" + (error is null ? "" : ": " + error),
        });
        return sb.ToString();
    }

    /// <summary>"FLAC, compression level N", "MP3, VBR VN" or "MP3, CBR N kbit/s".</summary>
    public static string Quality(EncodeSettings e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Format switch
        {
            RipFormat.Flac => I($"FLAC, compression level {e.FlacLevel}"),
            _ when e.Mp3Mode == Mp3Mode.Cbr => I($"MP3, CBR {e.Mp3CbrKbps} kbit/s"),
            _ => I($"MP3, VBR V{e.Mp3VbrQuality}"),
        };
    }

    private static string TrackLine(RipTrackJob job, RipTrackResult? r)
    {
        var t = job.Track;
        var head = I($"Track {t.Number:D2}  LBA {t.StartLba}-{t.EndLba - 1}  ");
        if (r is null)
        {
            return head + "Not ripped";
        }

        var verdict = r.Suspect ? "Suspect (" + SuspectReasons(r) + ")" : "Matched";
        return head + verdict
               + I($"  rereads {r.Rereads}")
               + "  suspect LBAs: " + Ranges(r.SuspectLbas)
               + I($"  CRC32 {r.Crc32:X8}")
               + "  file: " + job.Path;
    }

    private static string SuspectReasons(RipTrackResult r)
    {
        var reasons = new List<string>();
        if (r.UnresolvedBlocks > 0)
        {
            reasons.Add(I($"unresolved blocks {r.UnresolvedBlocks}, unreadable sectors {r.UnreadableSectors}, C2 sectors {r.C2Sectors}"));
        }

        if (r.CacheFlushIncomplete)
        {
            reasons.Add("drive cache flush incomplete: a match may have come from the drive cache");
        }

        return reasons.Count == 0 ? "unknown reason" : string.Join("; ", reasons);
    }

    // Ascending LBAs as "a-b, c": consecutive runs collapsed.
    private static string Ranges(IReadOnlyList<long> lbas)
    {
        if (lbas.Count == 0)
        {
            return "none";
        }

        var parts = new List<string>();
        var from = lbas[0];
        var to = from;
        for (var i = 1; i <= lbas.Count; i++)
        {
            if (i < lbas.Count && lbas[i] == to + 1)
            {
                to = lbas[i];
                continue;
            }

            parts.Add(from == to ? I($"{from}") : I($"{from}-{to}"));
            if (i < lbas.Count)
            {
                from = to = lbas[i];
            }
        }

        return string.Join(", ", parts);
    }

    private static void Field(StringBuilder sb, string name, string value) =>
        sb.Append((name + ":").PadRight(20)).AppendLine(value);

    private static string Date(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan d) =>
        d < TimeSpan.Zero ? "00:00:00" : I($"{(int)d.TotalHours:00}:{d.Minutes:00}:{d.Seconds:00}");

    private static string I(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
