using System.Buffers.Binary;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.CdText;

/// <summary>Statistics of one CD-Text read (one READ TOC format 5 reply).</summary>
/// <param name="Packs">18-byte packs in the reply.</param>
/// <param name="BadCrc">Packs whose CRC is invalid.</param>
/// <param name="ValidSequences">Sequence numbers (pack byte 2) of the usable packs (<see cref="CdTextPackMerger.IsUsable"/>), ascending, distinct.</param>
public sealed record CdTextReadStats(int Packs, int BadCrc, IReadOnlyList<int> ValidSequences);

/// <summary>Character code and language of block 0 from the SIZE_INFO (0x8F) packs.</summary>
/// <param name="CharacterCode">0x00 ISO-8859-1, 0x01 ASCII, 0x80 MS-JIS.</param>
/// <param name="FirstTrack">First track number.</param>
/// <param name="LastTrack">Last track number.</param>
/// <param name="LastSequence">Highest sequence number of block 0.</param>
/// <param name="LanguageCode">EBU Tech 3264 language code of block 0 (0x09 English, 0x0A Spanish).</param>
public sealed record CdTextSizeInfo(byte CharacterCode, byte FirstTrack, byte LastTrack, byte LastSequence, byte LanguageCode);

/// <summary>
/// Merges the packs of several reads of the same CD-Text block: for each sequence number (pack byte 2) the first
/// usable pack (<see cref="IsUsable"/>: valid CRC and a header <see cref="CdTextEncoder.Decode"/> accepts) is kept.
/// A pack lost or corrupted in one read can therefore be recovered from another.
/// </summary>
public sealed class CdTextPackMerger
{
    private const int PayloadSize = 12;

    private readonly SortedDictionary<int, byte[]> _valid = [];
    private readonly HashSet<int> _badCrc = [];

    /// <summary>Reads added so far.</summary>
    public int Reads { get; private set; }

    /// <summary>Sequence numbers with a usable pack in at least one read, ascending.</summary>
    public IReadOnlyCollection<int> ValidSequences => _valid.Keys;

    /// <summary>
    /// Sequence numbers (byte 2 as read, which the bad CRC does not protect) of packs received with a bad CRC in at
    /// least one read and never received usable in any read.
    /// </summary>
    public IReadOnlyCollection<int> BadCrcSequences => _badCrc.Where(s => !_valid.ContainsKey(s)).Order().ToList();

    /// <summary>
    /// True when <paramref name="pack"/> (18 bytes) has a valid CRC, a pack type 0x80..0x8F and is a block-0
    /// single-byte pack: the packs <see cref="CdTextEncoder.Decode"/> uses.
    /// </summary>
    public static bool IsUsable(ReadOnlySpan<byte> pack) =>
        CdTextCrc.IsValid(pack) && pack[0] >= 0x80 && pack[0] <= 0x8F && (pack[3] & 0xF0) == 0;

    /// <summary>
    /// The raw packs of a READ TOC/PMA/ATIP format 5 reply: the bytes after the 4-byte header, up to the data length
    /// of the header (clamped to the reply). Empty for a reply of 4 bytes or less.
    /// </summary>
    public static ReadOnlySpan<byte> Format5Packs(ReadOnlySpan<byte> reply)
    {
        if (reply.Length <= 4)
        {
            return [];
        }

        var end = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(reply) + 2, reply.Length);
        return reply.Slice(4, Math.Max(0, end - 4));
    }

    /// <summary>Adds the raw packs of one read (trailing bytes short of a whole pack are ignored).</summary>
    public CdTextReadStats Add(ReadOnlySpan<byte> packs)
    {
        Reads++;
        var count = 0;
        var bad = 0;
        var seqs = new SortedSet<int>();
        for (var i = 0; i + CdTextEncoder.PackSize <= packs.Length; i += CdTextEncoder.PackSize)
        {
            var pack = packs.Slice(i, CdTextEncoder.PackSize);
            count++;
            if (!CdTextCrc.IsValid(pack))
            {
                bad++;
                _badCrc.Add(pack[2]);
                continue;
            }

            if (IsUsable(pack))
            {
                seqs.Add(pack[2]);
                _valid.TryAdd(pack[2], pack.ToArray());
            }
        }

        return new CdTextReadStats(count, bad, seqs.ToList());
    }

    /// <summary>The merged usable packs, by ascending sequence number.</summary>
    public byte[] MergedPacks() => _valid.Values.SelectMany(p => p).ToArray();

    /// <summary>Decodes the merged packs (<see cref="CdTextEncoder.Decode"/>).</summary>
    public IReadOnlyDictionary<(CdTextField, int track), string> Decode() => CdTextEncoder.Decode(MergedPacks());

    /// <summary>Block 0's SIZE_INFO from the merged packs, or null unless all three 0x8F packs of block 0 are usable.</summary>
    public CdTextSizeInfo? SizeInfo() => ReadSizeInfo(MergedPacks());

    /// <summary>Block 0's SIZE_INFO from raw packs, or null unless all three 0x8F packs of block 0 are usable.</summary>
    public static CdTextSizeInfo? ReadSizeInfo(ReadOnlySpan<byte> packs)
    {
        var info = new byte[3 * PayloadSize];
        var parts = 0;
        for (var i = 0; i + CdTextEncoder.PackSize <= packs.Length; i += CdTextEncoder.PackSize)
        {
            var pack = packs.Slice(i, CdTextEncoder.PackSize);
            if (pack[0] == 0x8F && pack[1] <= 2 && IsUsable(pack) && (parts & (1 << pack[1])) == 0)
            {
                pack.Slice(4, PayloadSize).CopyTo(info.AsSpan(pack[1] * PayloadSize));
                parts |= 1 << pack[1];
            }
        }

        return parts == 7 ? new CdTextSizeInfo(info[0], info[1], info[2], info[20], info[28]) : null;
    }
}
