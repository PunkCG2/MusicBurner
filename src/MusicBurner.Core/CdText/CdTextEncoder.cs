// CD-Text encoder/decoder (spec §6.3, §7.1, §7.2).
//
// Step 0 research — sources read on 2026-12-04:
//  [1] libburn doc/cdtext.txt (T. Schmitt, based on MMC-3 r10g Annex J and Sony cdtext.zip):
//      https://dev.lovelyhq.com/libburnia/libburn/raw/branch/master/doc/cdtext.txt
//  [2] libburn doc/cookbook.txt, SAO section "If CD-TEXT shall be written into Lead-in":
//      https://dev.lovelyhq.com/libburnia/libburn/raw/branch/master/doc/cookbook.txt
//  [3] libburn libburn/cdtext.c (burn_create_new_pack, burn_create_tybl_packs,
//      burn_decide_cdtext_tab, burn_create_bl_size_packs, crc_11021) and libburn/write.c
//      (burn_write_leadin_cdtext): same repository, branch master.
//  [4] cdrdao dao/CdTextSubChannelEncoder.cc (buildSubChannels), dao/PWSubChannel96.cc
//      (setRawRWdata) and dao/GenericMMC.cc (cue sheet lead-in data form 0x41):
//      https://github.com/cdrdao/cdrdao (master).
//  MMC-3 Annex J itself was not fetched; [1] and [3] quote it for the pack layout and CRC.
//
// Conclusions:
//  (a) Pack header (4 bytes) [1][3]: byte 0 = pack type (0x80..0x8F); byte 1 = track number
//      of the text whose first byte starts this pack's payload (0 = disc; for 0x8F the part
//      0,1,2); byte 2 = sequence counter of the block (0..255); byte 3 = bit7 double-byte flag,
//      bits 4-6 block number, bits 0-3 character position = characters of that text already
//      sent in previous packs, capped at 15 (binary prefix of 0x87 not counted). Then 12
//      payload bytes (NUL-terminated texts packed back to back; a pack type's last pack is
//      zero-padded; types never share a pack) and a 2-byte CRC: CRC-16 x^16+x^12+x^5+1,
//      initial 0, MSB first over bytes 0..15, inverted, big-endian. A track text identical
//      to the previous track's text (non-empty) is sent as TAB+NUL ("\t\0"); libburn never
//      uses TAB for the first track. Pack types are emitted in ascending order; if a
//      per-track type (0x80..0x85, 0x8E) is present, the disc and every track get a string.
//  (b) Lead-in transport [2][3][4]: each 18-byte pack is split into 24 six-bit symbols
//      (3 bytes → 4 symbols, MSB first, top two bits of every symbol 0); 4 packs = 96 bytes
//      per lead-in sector written with cue-sheet data form 0x41; the pack list is repeated
//      cyclically up to LBA -150. Neither libburn (write.c, burn_write_leadin_cdtext) nor
//      cdrdao (PWSubChannel96::setRawRWdata) applies Reed-Solomon or interleaving: the host
//      sends the packed R-W data and the drive formats the sub-channel. The reviewer's
//      statement is CONFIRMED. cdrdao repeats the pack list so that a whole number of
//      cycles fills whole sectors (count % 4 == 0 → n/4 sectors, == 2 → n/2, else n) —
//      the same rule implemented by ToLeadInSectors.
//  (c) SIZE_INFO (0x8F) [1][3]: three packs at the end of the block, track byte 0,1,2,
//      forming a 36-byte record: 0 character code (0x00 ISO-8859-1, 0x01 ASCII, 0x80 MS-JIS);
//      1 first track; 2 last track; 3 copyright (0 = no); 4..19 pack count of types
//      0x80..0x8F (0x8F counts its own 3); 20..27 highest sequence number of blocks 0..7;
//      28..35 language code of blocks 0..7 (0x09 English, 0x0A Spanish).
//
// Reference vectors used by the tests: the 22 NIGHTCATS packs and the Sony 0x88/0x89/0x8F
// packs in [1] (CRC and full encoder output), and the 6-bit split example in [2].
using System.Text;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.CdText;

/// <summary>CD-Text encoding options: block language (default 0x0A Spanish), charset and compatibility mode.</summary>
/// <param name="LanguageCode">EBU Tech 3264 language code written to SIZE_INFO.</param>
/// <param name="AsciiOnly">True: 7-bit ASCII (transliterated); false: ISO-8859-1.</param>
/// <param name="CompatMode">
/// Experimental, for car players that do not show the album title: every track text is written in
/// full (no TAB "same as previous track"), and the album title is also sent as the disc MESSAGE
/// when the project has no message of its own.
/// </param>
public sealed record CdTextOptions(byte LanguageCode = 0x0A, bool AsciiOnly = false, bool CompatMode = false);

/// <summary>Builds, serializes for the lead-in, and decodes a single CD-Text block (block 0).</summary>
public static class CdTextEncoder
{
    /// <summary>Size of a CD-Text pack in bytes (4 header + 12 payload + 2 CRC).</summary>
    public const int PackSize = 18;

    /// <summary>Maximum number of text packs per block (plus 3 SIZE_INFO packs).</summary>
    public const int MaxTextPacks = 253;

    private const int PayloadSize = 12;
    private const byte SizeInfoType = 0x8F;
    private const byte GenreType = 0x87;
    private const byte CodeType = 0x8E;

    private static readonly (byte Type, CdTextField Field)[] TextTypes =
    [
        (0x80, CdTextField.Title),
        (0x81, CdTextField.Performer),
        (0x82, CdTextField.Songwriter),
        (0x83, CdTextField.Composer),
        (0x84, CdTextField.Arranger),
        (0x85, CdTextField.Message),
    ];

    /// <summary>
    /// Encodes the project's CD-Text into one block. Returns a block with no packs if the
    /// project has no CD-Text at all. Throws <see cref="InvalidOperationException"/> if the
    /// text needs more than <see cref="MaxTextPacks"/> packs (check <see cref="CdTextUsage"/> first).
    /// </summary>
    public static CdTextBlock Encode(BurnProject p, CdTextOptions o)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(o);

        var writer = BuildTextPacks(p, o);
        if (writer.PackCount == 0)
        {
            return new CdTextBlock(o.LanguageCode, ReadOnlyMemory<byte>.Empty);
        }

        if (writer.PackCount > MaxTextPacks)
        {
            throw new InvalidOperationException(
                $"CD-Text needs {writer.PackCount} text packs; the limit is {MaxTextPacks}.");
        }

        // Character code 0x00 (ISO-8859-1) even when AsciiOnly: ASCII is a subset of ISO-8859-1
        // and 0x00 is the code players handle best.
        writer.WriteSizeInfo(0x00, p.Tracks.Count, o.LanguageCode);
        return new CdTextBlock(o.LanguageCode, writer.ToArray());
    }

    /// <summary>Number of text packs (SIZE_INFO excluded) the project needs; may exceed the limit.</summary>
    internal static int CountTextPacks(BurnProject p, CdTextOptions o) => BuildTextPacks(p, o).PackCount;

    /// <summary>
    /// Serializes the block for the lead-in: each pack becomes 24 six-bit symbols, 4 packs per
    /// 96-byte sector. The block is repeated until the pack count is a multiple of 4, so the
    /// result can be written cyclically. No Reed-Solomon, no interleaving (see header).
    /// </summary>
    public static byte[] ToLeadInSectors(CdTextBlock b)
    {
        ArgumentNullException.ThrowIfNull(b);
        var packs = b.Packs.Span;
        if (packs.Length % PackSize != 0)
        {
            throw new ArgumentException("CD-Text packs must be a multiple of 18 bytes.", nameof(b));
        }

        int n = packs.Length / PackSize;
        if (n == 0)
        {
            return [];
        }

        int repeats = 4 / Gcd(n, 4);
        var result = new byte[repeats * n * 24];
        int o = 0;
        for (int r = 0; r < repeats; r++)
        {
            for (int i = 0; i < packs.Length; i += 3)
            {
                byte b0 = packs[i], b1 = packs[i + 1], b2 = packs[i + 2];
                result[o++] = (byte)(b0 >> 2);
                result[o++] = (byte)(((b0 << 4) & 0x30) | (b1 >> 4));
                result[o++] = (byte)(((b1 << 2) & 0x3C) | (b2 >> 6));
                result[o++] = (byte)(b2 & 0x3F);
            }
        }

        return result;
    }

    /// <summary>
    /// Decodes block-0 single-byte text packs. <paramref name="packs"/> must be raw 18-byte packs
    /// only: strip the 4-byte response header of READ TOC/PMA/ATIP format 5 before calling.
    /// Packs with a bad CRC, of another block or double-byte are skipped; duplicate sequence
    /// numbers keep the first valid pack. Packs of one type carry consecutive sequence numbers:
    /// at the first gap (a lost pack) decoding of that type stops, keeping only the strings
    /// completed before it, so text from both sides of the gap is never merged. If the first
    /// pack of a type starts in the middle of a string (character position &gt; 0), that partial
    /// string is dropped. TAB is resolved to the previous track's text. Empty strings are
    /// omitted. Keys: 0x80..0x85 → Title..Message, 0x87 → Genre (text part, or the code's name
    /// if no text), 0x8E → UpcEan (track 0) / Isrc (tracks).
    /// </summary>
    public static IReadOnlyDictionary<(CdTextField, int track), string> Decode(ReadOnlySpan<byte> packs)
    {
        var bySeq = new SortedDictionary<int, byte[]>();
        for (int i = 0; i + PackSize <= packs.Length; i += PackSize)
        {
            var pack = packs.Slice(i, PackSize);
            if (!CdTextCrc.IsValid(pack) || pack[0] < 0x80 || pack[0] > 0x8F || (pack[3] & 0xF0) != 0)
            {
                continue;
            }

            bySeq.TryAdd(pack[2], pack.ToArray());
        }

        var result = new Dictionary<(CdTextField, int), string>();
        foreach (var group in bySeq.Values.GroupBy(x => x[0]))
        {
            byte type = group.Key;
            var list = ContiguousRun(group.ToList());
            var stream = list.SelectMany(x => x.Skip(4).Take(PayloadSize)).ToArray();
            int track = list[0][1];

            if (type == GenreType)
            {
                DecodeGenre(stream, result);
                continue;
            }

            if (type != CodeType && Array.FindIndex(TextTypes, t => t.Type == type) < 0)
            {
                continue;
            }

            string? previous = null;
            int start = 0;
            if ((list[0][3] & 0x0F) != 0)
            {
                // The type's first pack was lost: its payload continues a string whose start is
                // missing. Skip to the next string.
                int nul = Array.IndexOf(stream, (byte)0);
                if (nul < 0)
                {
                    continue;
                }

                start = nul + 1;
                track++;
            }

            for (int i = start; i < stream.Length; i++)
            {
                if (stream[i] != 0)
                {
                    continue;
                }

                string text = Encoding.Latin1.GetString(stream, start, i - start);
                if (text == "\t" && previous is not null)
                {
                    text = previous;
                }

                if (text.Length > 0)
                {
                    result[(FieldOf(type, track), track)] = text;
                }

                previous = text;
                track++;
                start = i + 1;
            }
        }

        return result;
    }

    /// <summary>Packs of one type sorted by sequence number, cut at the first sequence gap.</summary>
    private static List<byte[]> ContiguousRun(List<byte[]> sorted)
    {
        int n = 1;
        while (n < sorted.Count && sorted[n][2] == sorted[n - 1][2] + 1)
        {
            n++;
        }

        return n == sorted.Count ? sorted : sorted.GetRange(0, n);
    }

    private static void DecodeGenre(byte[] stream, Dictionary<(CdTextField, int), string> result)
    {
        if (stream.Length < 2)
        {
            return;
        }

        ushort code = (ushort)((stream[0] << 8) | stream[1]);
        int end = Array.IndexOf(stream, (byte)0, 2);
        string text = Encoding.Latin1.GetString(stream, 2, (end < 0 ? stream.Length : end) - 2);
        if (text.Length == 0 && code > GenreCodes.NotDefined)
        {
            text = GenreCodes.NameOf(code) ?? string.Empty;
        }

        if (text.Length > 0)
        {
            result[(CdTextField.Genre, 0)] = text;
        }
    }

    private static CdTextField FieldOf(byte type, int track) => type switch
    {
        CodeType => track == 0 ? CdTextField.UpcEan : CdTextField.Isrc,
        _ => TextTypes[type - 0x80].Field,
    };

    private static PackWriter BuildTextPacks(BurnProject p, CdTextOptions o)
    {
        var w = new PackWriter();
        var tracks = p.Tracks;

        foreach (var (type, field) in TextTypes)
        {
            string disc = Text(p.Disc.Values.TryGetValue(field, out var d) ? d : null, o.AsciiOnly);
            if (o.CompatMode && field == CdTextField.Message && disc.Length == 0)
            {
                disc = Text(p.Disc.Values.TryGetValue(CdTextField.Title, out var title) ? title : null, o.AsciiOnly);
            }

            // Message is disc-only in the model (Effective would copy the disc message to every
            // track); tracks send an empty string for it.
            var perTrack = tracks
                .Select(t => field == CdTextField.Message ? string.Empty : Text(p.Effective(t, field), o.AsciiOnly))
                .ToList();
            WriteDiscAndTracks(w, type, disc, perTrack, useTab: !o.CompatMode);
        }

        string? genre = p.Disc.Values.TryGetValue(CdTextField.Genre, out var g) ? g : null;
        if (!string.IsNullOrEmpty(genre))
        {
            ushort code = GenreCodes.FromText(genre);
            // Genre supplementary text is always ASCII (libburn doc/cdtext.txt).
            var bytes = new List<byte> { (byte)(code >> 8), (byte)code };
            bytes.AddRange(Encoding.Latin1.GetBytes(Text(genre, asciiOnly: true)));
            bytes.Add(0);
            w.WriteText(GenreType, 0, bytes.ToArray(), binaryPrefix: 2);
            w.Finish();
        }

        // 0x8E: UPC/EAN for the disc, ISRC per track (ASCII; Isrc never inherits). Invalid codes are not written;
        // the UPC/EAN is written in its 13-digit form, like the MCN.
        string upc = RedBookCodes.ToMcn(p.Disc.Values.TryGetValue(CdTextField.UpcEan, out var u) ? u : null) ?? string.Empty;
        var isrcs = tracks.Select(t => RedBookCodes.ToIsrc(p.Effective(t, CdTextField.Isrc)) ?? string.Empty).ToList();
        WriteDiscAndTracks(w, CodeType, upc, isrcs, useTab: !o.CompatMode);

        return w;
    }

    private static string Text(string? value, bool asciiOnly) =>
        string.IsNullOrEmpty(value) ? string.Empty : Transliterator.ToCharset(value, asciiOnly).text;

    private static void WriteDiscAndTracks(PackWriter w, byte type, string disc, IReadOnlyList<string> tracks, bool useTab)
    {
        if (disc.Length == 0 && tracks.All(t => t.Length == 0))
        {
            return;
        }

        w.WriteText(type, 0, Terminated(disc), binaryPrefix: 0);
        for (int i = 0; i < tracks.Count; i++)
        {
            bool sameAsPrevious = useTab && i > 0 && tracks[i].Length > 0 &&
                string.Equals(tracks[i], tracks[i - 1], StringComparison.Ordinal);
            byte[] bytes = sameAsPrevious ? [0x09, 0x00] : Terminated(tracks[i]);
            w.WriteText(type, i + 1, bytes, binaryPrefix: 0);
        }

        w.Finish();
    }

    private static byte[] Terminated(string s)
    {
        var bytes = new byte[s.Length + 1];
        Encoding.Latin1.GetBytes(s, bytes);
        return bytes;
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    /// <summary>Accumulates packs of one block, following libburn's burn_create_tybl_packs.</summary>
    private sealed class PackWriter
    {
        private readonly List<byte[]> _packs = [];
        private readonly int[] _typeCounts = new int[16];
        private byte[]? _current;
        private int _used;

        public int PackCount => _packs.Count + (_current is null ? 0 : 1);

        public void WriteText(byte type, int track, byte[] bytes, int binaryPrefix)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if (_current is null || _used >= PayloadSize)
                {
                    Finish();
                    int charPos = Math.Clamp(i - binaryPrefix, 0, 15);
                    _current = new byte[PackSize];
                    _current[0] = type;
                    _current[1] = (byte)track;
                    _current[2] = (byte)_packs.Count;
                    _current[3] = (byte)charPos; // block 0, single-byte characters
                    _typeCounts[type - 0x80]++;
                    _used = 0;
                }

                _current[4 + _used++] = bytes[i];
            }
        }

        /// <summary>Closes the current pack (zero padding + CRC).</summary>
        public void Finish()
        {
            if (_current is null)
            {
                return;
            }

            CdTextCrc.Apply(_current);
            _packs.Add(_current);
            _current = null;
            _used = 0;
        }

        public void WriteSizeInfo(byte charCode, int trackCount, byte language)
        {
            Finish();
            var info = new byte[36];
            info[0] = charCode;
            info[1] = 1;
            info[2] = (byte)trackCount;
            info[3] = 0;
            _typeCounts[SizeInfoType - 0x80] = 3;
            for (int i = 0; i < 16; i++)
            {
                info[4 + i] = (byte)_typeCounts[i];
            }

            info[20] = (byte)(_packs.Count + 3 - 1);
            info[28] = language;

            for (int part = 0; part < 3; part++)
            {
                var pack = new byte[PackSize];
                pack[0] = SizeInfoType;
                pack[1] = (byte)part;
                pack[2] = (byte)_packs.Count;
                Array.Copy(info, part * PayloadSize, pack, 4, PayloadSize);
                CdTextCrc.Apply(pack);
                _packs.Add(pack);
            }
        }

        public byte[] ToArray() => _packs.SelectMany(x => x).ToArray();

    }
}
