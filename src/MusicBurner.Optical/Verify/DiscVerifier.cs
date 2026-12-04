using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Verify;

/// <summary>
/// Post-burn verification (spec §9.5) over the shared MMC engine:
/// <list type="number">
/// <item>TOC: READ TOC format 0; every track start (index 1), the track range and the lead-out must match the layout,
/// and every track must be audio.</item>
/// <item>CD-Text: READ TOC format 5; the decoded packs must equal the decoded burned block. ILLEGAL REQUEST 24/00 or
/// 20/00 means the drive cannot read CD-Text: <see cref="CdTextVerify.NotVerifiable"/>, not an error.</item>
/// <item>Audio: READ CD (BEh) in chunks of at most <see cref="IMmcTransport.MaxTransferBytes"/>, with C2 pointers when
/// feature 001Eh reports them. The read offset is found once (<see cref="OffsetFinder"/>) and applied to the whole
/// disc; |offset| samples at each disc extreme are excluded. Each sample is compared with the PCM image.</item>
/// </list>
/// Does not take or release exclusive access: the caller refreshes the medium first (<see cref="MediaRefresher"/>).
/// </summary>
public sealed class DiscVerifier : IDiscVerifier
{
    private const int SamplesPerSector = OffsetFinder.SamplesPerSector;
    private const int AudioBytes = 2352;
    private const int C2Bytes = 294;
    private const long ImageLbaBase = 150; // image frame 0 = LBA −150

    /// <summary>Read offset search window, in samples (±5 sectors).</summary>
    public int OffsetWindowSamples { get; init; } = OffsetFinder.DefaultWindowSamples;

    /// <inheritdoc />
    /// <remarks>
    /// A track is OK when none of its sectors differs. Unreadable sectors (MEDIUM ERROR after a per-sector retry)
    /// count as differing. C2 errors are reported per track (sectors with at least one C2 flag) without failing the
    /// track on their own: the sample comparison is authoritative. CRC32 is over the offset-corrected read samples
    /// of the track.
    /// </remarks>
    public VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image,
                               CdTextBlock? cdText, IProgress<BurnProgress> p, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(image);

        var dev = new MmcDevice(t);
        p?.Report(new BurnProgress(BurnPhase.Verifying, 0));

        ct.ThrowIfCancellationRequested();
        var tocOk = VerifyToc(dev, layout);

        ct.ThrowIfCancellationRequested();
        var text = VerifyCdText(dev, cdText);

        ct.ThrowIfCancellationRequested();
        var c2 = SupportsC2(dev) && t.MaxTransferBytes >= AudioBytes + C2Bytes;
        if (t.MaxTransferBytes < AudioBytes)
        {
            throw new OpticalException($"Transfer limit {t.MaxTransferBytes} is smaller than one CD-DA sector");
        }

        var offset = FindOffset(dev, layout, image, ct) ?? 0;
        var tracks = CompareAudio(dev, layout, image, offset, c2, p, ct);

        p?.Report(new BurnProgress(BurnPhase.Verifying, 1));
        return new VerifyReport(tocOk, text, tracks, offset);
    }

    private static bool VerifyToc(MmcDevice dev, DiscLayout layout)
    {
        byte[] toc;
        try
        {
            toc = dev.ReadToc(0, 1);
        }
        catch (OpticalException)
        {
            return false;
        }

        if (toc.Length < 4 || layout.Tracks.Count == 0)
        {
            return false;
        }

        var end = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(toc) + 2, toc.Length);
        var starts = new Dictionary<int, long>();
        long? leadOut = null;
        for (var o = 4; o + 8 <= end; o += 8)
        {
            var control = toc[o + 1] & 0x0F;
            var number = toc[o + 2];
            var lba = BinaryPrimitives.ReadInt32BigEndian(toc.AsSpan(o + 4));
            if (number == 0xAA)
            {
                leadOut = lba;
            }
            else if ((control & 0x04) != 0)
            {
                return false; // data track
            }
            else
            {
                starts[number] = lba;
            }
        }

        return toc[2] == layout.Tracks[0].Number
            && toc[3] == layout.Tracks[^1].Number
            && starts.Count == layout.Tracks.Count
            && layout.Tracks.All(tr => starts.TryGetValue(tr.Number, out var s) && s == tr.Index1Lba)
            && leadOut == layout.LeadOutLba;
    }

    private static CdTextVerify VerifyCdText(MmcDevice dev, CdTextBlock? burned)
    {
        if (burned is null || burned.Packs.IsEmpty)
        {
            return CdTextVerify.Absent;
        }

        byte[] r;
        try
        {
            r = dev.ReadToc(5, 0);
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 5, Asc: 0x24 or 0x20, Ascq: 0 })
        {
            return CdTextVerify.NotVerifiable;
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 3 })
        {
            return CdTextVerify.Mismatch; // MEDIUM ERROR reading the lead-in
        }

        // Format 5 response: 4-byte header (data length, reserved), then the raw 18-byte packs.
        var packs = ReadOnlySpan<byte>.Empty;
        if (r.Length > 4)
        {
            var end = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(r) + 2, r.Length);
            packs = r.AsSpan(4, Math.Max(0, end - 4));
        }

        var expected = CdTextEncoder.Decode(burned.Packs.Span);
        var actual = CdTextEncoder.Decode(packs);
        return expected.Count == actual.Count
            && expected.All(kv => actual.TryGetValue(kv.Key, out var v) && string.Equals(v, kv.Value, StringComparison.Ordinal))
            ? CdTextVerify.Ok
            : CdTextVerify.Mismatch;
    }

    // GET CONFIGURATION, only feature 001Eh (CD Read): descriptor byte 4 bit 1 = C2 Flags (MMC-6 §5.3.20).
    private static bool SupportsC2(MmcDevice dev)
    {
        try
        {
            var r = dev.GetConfiguration(0x001E, requestType: 2, allocation: 64);
            return r.Length >= 8 + 5
                && BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(8)) == 0x001E
                && (r[12] & 0x02) != 0;
        }
        catch (OpticalException)
        {
            return false;
        }
    }

    private int? FindOffset(MmcDevice dev, DiscLayout layout, IPcmImage image, CancellationToken ct)
    {
        var total = layout.LeadOutLba * SamplesPerSector;
        var anchor = FirstNonSilentSample(image, total, ct);
        if (anchor < 0)
        {
            return null; // all silent: compared as silence, no offset
        }

        var w = OffsetWindowSamples;
        var firstSector = Math.Max(0, anchor - w) / SamplesPerSector;
        var endSector = Math.Min(layout.LeadOutLba, (anchor + SamplesPerSector + w + SamplesPerSector - 1) / SamplesPerSector);
        var sectors = (int)(endSector - firstSector);

        var read = new byte[sectors * AudioBytes];
        var expected = new byte[read.Length];
        ReadImage(image, (firstSector + ImageLbaBase) * SamplesPerSector, expected);
        var unreadable = new bool[sectors];
        ReadAudio(dev, firstSector, sectors, c2: false, read, null, unreadable, ct);
        if (unreadable.Any(u => u))
        {
            return null;
        }

        return OffsetFinder.Find(MemoryMarshal.Cast<byte, short>(expected.AsSpan()), MemoryMarshal.Cast<byte, short>(read.AsSpan()), w);
    }

    // Disc sample index (0 = LBA 0) of the first non-zero image sample in the program area, or −1.
    private static long FirstNonSilentSample(IPcmImage image, long total, CancellationToken ct)
    {
        var buf = new byte[64 * AudioBytes];
        for (long pos = 0; pos < total; pos += buf.Length / 4)
        {
            ct.ThrowIfCancellationRequested();
            var n = image.Read(pos + ImageLbaBase * SamplesPerSector, buf);
            n = (int)Math.Min(n, (total - pos) * 4);
            var i = buf.AsSpan(0, n).IndexOfAnyExcept((byte)0);
            if (i >= 0)
            {
                return pos + i / 4;
            }

            if (n == 0)
            {
                break;
            }
        }

        return -1;
    }

    private static List<TrackVerify> CompareAudio(MmcDevice dev, DiscLayout layout, IPcmImage image, int offset,
                                                  bool c2, IProgress<BurnProgress>? p, CancellationToken ct)
    {
        var tracks = layout.Tracks;
        var acc = tracks.Select(_ => new TrackAcc()).ToArray();
        var totalSectors = layout.LeadOutLba;
        var total = totalSectors * SamplesPerSector;
        var abs = Math.Abs(offset);
        long compareFrom = abs, compareTo = total - abs; // disc sample range compared (expected positions)

        var sectorBytes = AudioBytes + (c2 ? C2Bytes : 0);
        var chunk = Math.Max(1, dev.Transport.MaxTransferBytes / sectorBytes);
        var read = new byte[chunk * AudioBytes];
        var flags = c2 ? new byte[chunk * C2Bytes] : null;
        var expected = new byte[chunk * AudioBytes];
        var unreadable = new bool[chunk];

        for (long lba = 0; lba < totalSectors; lba += chunk)
        {
            ct.ThrowIfCancellationRequested();
            var n = (int)Math.Min(chunk, totalSectors - lba);
            var bytes = n * AudioBytes;
            Array.Clear(unreadable);
            ReadAudio(dev, lba, n, c2, read.AsSpan(0, bytes), flags, unreadable, ct);

            if (flags is not null)
            {
                for (var s = 0; s < n; s++)
                {
                    if (flags.AsSpan(s * C2Bytes, C2Bytes).IndexOfAnyExcept((byte)0) >= 0)
                    {
                        var ti = TrackAt(tracks, lba + s);
                        if (ti >= 0)
                        {
                            acc[ti].C2++;
                        }
                    }
                }
            }

            // read[k] == expected[k + offset]: this chunk's read samples [k0, k0 + n·588) hold expected samples from
            // k0 + offset.
            var k0 = lba * SamplesPerSector;
            ReadImage(image, k0 + offset + ImageLbaBase * SamplesPerSector, expected.AsSpan(0, bytes));

            var from = Math.Max(k0 + offset, compareFrom);
            var to = Math.Min(k0 + offset + n * SamplesPerSector, compareTo);
            while (from < to)
            {
                // Segment within one expected sector (tracks are sector-aligned in expected positions).
                var sector = from / SamplesPerSector;
                var segEnd = Math.Min(to, (sector + 1) * SamplesPerSector);
                var ti = TrackAt(tracks, sector);
                var local = (int)(from - k0 - offset); // sample index within this chunk
                var len = (int)(segEnd - from);
                var r = read.AsSpan(local * 4, len * 4);
                if (ti >= 0)
                {
                    var a = acc[ti];
                    a.Crc.Append(r);
                    var bad = unreadable[local / SamplesPerSector] || unreadable[(local + len - 1) / SamplesPerSector]
                        || !r.SequenceEqual(expected.AsSpan(local * 4, len * 4));
                    if (bad && a.LastBadSector != sector)
                    {
                        a.LastBadSector = sector;
                        a.Differing++;
                    }
                }

                from = segEnd;
            }

            p?.Report(new BurnProgress(BurnPhase.Verifying, (double)(lba + n) / totalSectors));
        }

        return tracks.Select((tr, i) => new TrackVerify(tr.Number, acc[i].Differing == 0, acc[i].Differing, acc[i].C2,
                                                         acc[i].Crc.GetCurrentHashAsUInt32())).ToList();
    }

    // Reads n sectors from lba; audio into `audio` (n·2352), C2 pointers into `c2Flags` (n·294) when c2.
    // A chunk failing with MEDIUM ERROR is retried sector by sector; sectors still failing are flagged unreadable.
    private static void ReadAudio(MmcDevice dev, long lba, int n, bool c2, Span<byte> audio, byte[]? c2Flags,
                                  bool[] unreadable, CancellationToken ct)
    {
        var sectorBytes = AudioBytes + (c2 ? C2Bytes : 0);
        var buf = new byte[n * sectorBytes];
        try
        {
            var got = dev.ReadCd((int)lba, n, c2, buf);
            for (var s = got / sectorBytes; s < n; s++)
            {
                unreadable[s] = true; // short transfer
            }
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 3 } && n > 1)
        {
            for (var s = 0; s < n; s++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    dev.ReadCd((int)(lba + s), 1, c2, buf.AsSpan(s * sectorBytes, sectorBytes));
                }
                catch (OpticalException e) when (e.Sense is { Key: 3 })
                {
                    unreadable[s] = true;
                }
            }
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 3 })
        {
            unreadable[0] = true;
        }

        for (var s = 0; s < n; s++)
        {
            buf.AsSpan(s * sectorBytes, AudioBytes).CopyTo(audio[(s * AudioBytes)..]);
            if (c2 && c2Flags is not null)
            {
                buf.AsSpan(s * sectorBytes + AudioBytes, C2Bytes).CopyTo(c2Flags.AsSpan(s * C2Bytes));
            }
        }
    }

    private static void ReadImage(IPcmImage image, long frame, Span<byte> dest)
    {
        var n = image.Read(frame, dest);
        dest[n..].Clear();
    }

    // Index of the track owning disc sector `lba` ([max(0, Index0), End)), or −1.
    private static int TrackAt(IReadOnlyList<TrackLayout> tracks, long lba)
    {
        for (var i = 0; i < tracks.Count; i++)
        {
            if (lba >= Math.Max(0, tracks[i].Index0Lba) && lba < tracks[i].EndLba)
            {
                return i;
            }
        }

        return -1;
    }

    private sealed class TrackAcc
    {
        public Crc32 Crc { get; } = new();

        public int Differing { get; set; }

        public int C2 { get; set; }

        public long LastBadSector { get; set; } = -1;
    }
}
