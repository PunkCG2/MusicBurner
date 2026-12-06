using System.Buffers.Binary;

namespace MusicBurner.Optical.Play;

/// <summary>One track of the disc's TOC.</summary>
/// <param name="Number">Track number (1–99).</param>
/// <param name="StartLba">Start LBA (index 1).</param>
/// <param name="IsAudio">False for a data track (control bit 0x04).</param>
/// <param name="EndLba">
/// Exclusive end LBA: the start of the next track; the lead-out for the last track; for the last audio track followed
/// by a data track (CD-Extra), the data track start minus <see cref="DiscToc.MixedModeGapSectors"/>.
/// </param>
public sealed record TocTrack(int Number, long StartLba, bool IsAudio, long EndLba);

/// <summary>
/// Disc table of contents from READ TOC/PMA/ATIP format 0 (formatted TOC, LBA addressing; MMC-6 §6.26.3.2).
/// A reply with no lead-out descriptor (or too short) gives no tracks: not an audio CD.
/// </summary>
/// <param name="Tracks">All tracks, audio and data, by ascending number.</param>
/// <param name="LeadOutLba">Start LBA of the lead-out (0 when the reply has none).</param>
public sealed record DiscToc(IReadOnlyList<TocTrack> Tracks, long LeadOutLba)
{
    /// <summary>
    /// Sectors between the end of the audio session and the start of the data track on a CD-Extra (Blue Book): lead-out
    /// of session 1 (6750), lead-in of session 2 (4500) and the data track pregap (150).
    /// </summary>
    public const int MixedModeGapSectors = 11400;

    private const byte LeadOutTrack = 0xAA;
    private const int DataTrackControl = 0x04;

    /// <summary>The audio tracks, by ascending number.</summary>
    public IReadOnlyList<TocTrack> AudioTracks => Tracks.Where(t => t.IsAudio).ToList();

    /// <summary>True when the disc has at least one audio track.</summary>
    public bool HasAudio => Tracks.Any(t => t.IsAudio);

    /// <summary>
    /// Parses a READ TOC format 0 reply: 4-byte header (data length, first and last track), then 8-byte descriptors
    /// (byte 1 = ADR/control, byte 2 = track number, bytes 4–7 = start LBA, big-endian), the lead-out being track AAh.
    /// Descriptors beyond the header's data length or the reply are ignored.
    /// </summary>
    public static DiscToc Parse(ReadOnlySpan<byte> format0Reply)
    {
        if (format0Reply.Length < 4)
        {
            return new DiscToc([], 0);
        }

        var end = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(format0Reply) + 2, format0Reply.Length);
        var starts = new SortedDictionary<int, (long Lba, bool Audio)>();
        long? leadOut = null;
        for (var o = 4; o + 8 <= end; o += 8)
        {
            var control = format0Reply[o + 1] & 0x0F;
            var number = format0Reply[o + 2];
            long lba = BinaryPrimitives.ReadInt32BigEndian(format0Reply[(o + 4)..]);
            if (number == LeadOutTrack)
            {
                leadOut = lba;
            }
            else if (number is >= 1 and <= 99)
            {
                starts.TryAdd(number, (lba, (control & DataTrackControl) == 0));
            }
        }

        if (leadOut is not { } lo)
        {
            return new DiscToc([], 0);
        }

        var list = starts.ToList();
        var tracks = new List<TocTrack>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var (start, audio) = list[i].Value;
            long endLba;
            if (i + 1 < list.Count)
            {
                var (nextStart, nextAudio) = list[i + 1].Value;
                endLba = audio && !nextAudio ? Math.Max(start, nextStart - MixedModeGapSectors) : nextStart;
            }
            else
            {
                endLba = lo;
            }

            tracks.Add(new TocTrack(list[i].Key, start, audio, endLba));
        }

        return new DiscToc(tracks, lo);
    }
}
