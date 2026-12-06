using System.Globalization;
using MusicBurner.Core.CdText;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace QProbe;

/// <summary>
/// READ-ONLY CD-Text read-back diagnosis: sends READ TOC format 5 (43h) <c>reads</c> times through
/// <see cref="ReadOnlyGuard"/> and reports, per read, the reply length, pack count, bad-CRC packs and missing sequence
/// numbers; then merges the reads like the verifier does (<see cref="CdTextPackMerger"/>) and prints the decoded fields
/// and the SIZE_INFO (0x8F) character code and language. A pack bad in some reads only points at the drive's read-back;
/// a pack bad (or missing) in every read points at the disc (weak burn of the lead-in).
/// </summary>
public sealed class CdTextProbe(IMmcTransport transport, Action<string> log, int reads)
{
    private const int MaxHexPacksPerRead = 8;

    /// <summary>Runs the reads; 0 when at least one read returned packs, 1 otherwise.</summary>
    public int Run()
    {
        var dev = new MmcDevice(new ReadOnlyGuard(transport));
        var merger = new CdTextPackMerger();
        var perRead = new List<(int Read, int Bytes, CdTextReadStats? Stats, List<int> BadSeqs, string? Error)>();
        for (var k = 1; k <= reads; k++)
        {
            byte[] r;
            try
            {
                r = dev.ReadToc(5, 0, DiscVerifier.CdTextReadTimeout);
            }
            catch (OpticalException ex)
            {
                var sense = ex.Sense is { } s ? $" sense {s.Key:X2}/{s.Asc:X2}/{s.Ascq:X2}" : " no sense";
                perRead.Add((k, 0, null, [], $"FAILED ({ex.Message};{sense})"));
                continue;
            }

            var packs = CdTextPackMerger.Format5Packs(r);
            var badSeqs = new List<int>();
            var hex = 0;
            for (var i = 0; i + CdTextEncoder.PackSize <= packs.Length; i += CdTextEncoder.PackSize)
            {
                var pack = packs.Slice(i, CdTextEncoder.PackSize);
                if (!CdTextCrc.IsValid(pack))
                {
                    badSeqs.Add(pack[2]);
                    if (hex++ < MaxHexPacksPerRead)
                    {
                        log($"  read {k}: bad CRC pack #{i / CdTextEncoder.PackSize}: {Convert.ToHexString(pack)}");
                    }
                }
            }

            perRead.Add((k, r.Length, merger.Add(packs), badSeqs, null));
        }

        // Highest sequence number: from the merged SIZE_INFO if usable, else the highest valid one seen.
        var size = merger.SizeInfo();
        var highest = size?.LastSequence ?? (merger.ValidSequences.Count > 0 ? merger.ValidSequences.Max() : -1);
        var all = Enumerable.Range(0, highest + 1).ToList();

        log("");
        log($"Sequence numbers expected: 0..{highest} ({(size is null ? "highest valid pack seen; SIZE_INFO not readable" : "from SIZE_INFO")})");
        var badEveryRead = new HashSet<int>(all);
        var badSomeRead = new HashSet<int>();
        var answered = 0;
        foreach (var (read, bytes, stats, badSeqs, error) in perRead)
        {
            if (stats is null)
            {
                log($"Read {read}: {error}");
                continue;
            }

            answered++;
            var missing = all.Except(stats.ValidSequences).ToList();
            log(string.Create(CultureInfo.InvariantCulture,
                $"Read {read}: reply {bytes} bytes, {stats.Packs} packs, {stats.BadCrc} bad CRC{Seqs(" (seq ", badSeqs, ")")}, missing seq: {(missing.Count == 0 ? "none" : Seqs(string.Empty, missing, string.Empty))}"));
            badEveryRead.IntersectWith(missing);
            badSomeRead.UnionWith(missing);
        }

        if (answered == 0)
        {
            log("No read returned CD-Text packs.");
            return 1;
        }

        badSomeRead.ExceptWith(badEveryRead);
        log("");
        log(string.Create(CultureInfo.InvariantCulture,
            $"Merged {merger.Reads} reads: {all.Count(merger.ValidSequences.Contains)} of {all.Count} packs valid"));
        log($"Packs bad/missing in every read (disc side): {(badEveryRead.Count == 0 ? "none" : Seqs(string.Empty, badEveryRead.Order(), string.Empty))}");
        log($"Packs bad/missing in some reads only (read-back): {(badSomeRead.Count == 0 ? "none" : Seqs(string.Empty, badSomeRead.Order(), string.Empty))}");

        log("");
        if (size is null)
        {
            log("SIZE_INFO (0x8F): not readable (one of its three packs is missing or bad).");
        }
        else
        {
            log(string.Create(CultureInfo.InvariantCulture,
                $"SIZE_INFO (0x8F): character code 0x{size.CharacterCode:X2} ({CharCodeName(size.CharacterCode)}), language 0x{size.LanguageCode:X2} ({LanguageName(size.LanguageCode)}), tracks {size.FirstTrack}-{size.LastTrack}, last seq {size.LastSequence}"));
        }

        log("");
        log("Decoded fields (merged, type/track = text; track 0 = disc):");
        var fields = merger.Decode();
        if (fields.Count == 0)
        {
            log("  (none)");
        }

        foreach (var ((field, track), text) in fields.OrderBy(f => f.Key.Item1).ThenBy(f => f.Key.track))
        {
            log(string.Create(CultureInfo.InvariantCulture, $"  {field}/{track} = {text}"));
        }

        return 0;
    }

    private static string Seqs(string prefix, IEnumerable<int> seqs, string suffix)
    {
        var list = seqs.ToList();
        return list.Count == 0 ? string.Empty : prefix + string.Join(",", list) + suffix;
    }

    private static string CharCodeName(byte code) => code switch
    {
        0x00 => "ISO-8859-1",
        0x01 => "ASCII",
        0x80 => "MS-JIS",
        0x81 => "Korean",
        0x82 => "Mandarin",
        _ => "unknown",
    };

    private static string LanguageName(byte code) => code switch
    {
        0x00 => "unknown",
        0x05 => "Catalan",
        0x08 => "German",
        0x09 => "English",
        0x0A => "Spanish",
        0x0F => "French",
        0x15 => "Italian",
        0x21 => "Portuguese",
        _ => "other",
    };
}
