using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using MusicBurner.Core.Audio;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Verify;

/// <summary>
/// Post-burn verification (spec §9.5) over the shared MMC engine:
/// <list type="number">
/// <item>TOC: READ TOC format 0; every track start (index 1), the track range and the lead-out must match the layout,
/// and every track must be audio.</item>
/// <item>CD-Text: READ TOC format 5, up to <see cref="MaxCdTextReads"/> times; the packs of all reads are merged per
/// sequence number (<see cref="CdTextPackMerger"/>: first pack with a valid CRC), and the text decoded from them must
/// equal the text decoded from the burned block (<see cref="CdTextEncoder.Decode"/>, which ignores SIZE_INFO 0x8F packs,
/// so those are not compared). Reads stop once the text matches. <see cref="VerifyReport.CdTextDetail"/> gives the read
/// count, pack counts and differing fields for <see cref="CdTextVerify.Ok"/> and <see cref="CdTextVerify.Mismatch"/>. Any
/// ILLEGAL REQUEST (sense key 5) or other drive error means the drive cannot read CD-Text:
/// <see cref="CdTextVerify.NotVerifiable"/>, not an error. An empty reply is a <see cref="CdTextVerify.Mismatch"/> only
/// when feature 001Eh claims CD-Text read support.</item>
/// <item>Audio: SET CD SPEED read = maximum first (best effort, failures ignored), then READ CD (BEh) in chunks of at
/// most <see cref="IMmcTransport.MaxTransferBytes"/>, with C2 pointers when
/// feature 001Eh reports them. The read offset is found once (<see cref="OffsetFinder"/>, re-anchored on later tracks if
/// the first anchor does not match, at most <see cref="MaxOffsetAnchors"/> anchors) and applied to the whole disc;
/// |offset| samples at each disc extreme are excluded. Each sample is compared with the PCM image (in
/// <see cref="VerifyMode.Quick"/> only the sectors of the <see cref="Sampling"/> plan are read and compared). Progress is reported
/// after every READ CD; a stall guard (<see cref="StallTimeout"/>) ends a verification whose reads all keep failing.</item>
/// </list>
/// Does not take or release exclusive access: the caller refreshes the medium first (<see cref="MediaRefresher"/>).
/// </summary>
public sealed class DiscVerifier : IDiscVerifier
{
    private const int SamplesPerSector = OffsetFinder.SamplesPerSector;
    private const int AudioBytes = 2352;
    private const int C2Bytes = 294;
    private const long ImageLbaBase = 150; // image frame 0 = LBA −150

    /// <summary>Share of the Verifying progress given to the offset search (0–2 %); the comparison fills the rest.</summary>
    private const double SearchShare = 0.02;

    /// <summary>Read offset search window, in samples (±5 sectors).</summary>
    public int OffsetWindowSamples { get; init; } = OffsetFinder.DefaultWindowSamples;

    /// <summary>
    /// Most anchors tried by the offset search (the first non-silent sample, then later tracks). Each anchor is a seek,
    /// which on a real drive reading a poorly readable disc can take a minute; an undecodable disc never matches, so
    /// trying every track only delays the (sequential) comparison.
    /// </summary>
    public int MaxOffsetAnchors { get; init; } = 3;

    /// <summary>
    /// Stall guard: verification fails with <see cref="OpticalException"/> when the READ CDs issued since the last
    /// successful one have together spent this long failing. Only time inside failed commands counts: slow successful
    /// reads and image decoding never trip it.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Consecutive READ CD failures without sense data (command timeout, transport error) after which verification
    /// fails with a drive error. Isolated ones only make their chunk unreadable.
    /// </summary>
    public int MaxConsecutiveNoSenseFailures { get; init; } = 3;

    /// <summary>Sampling plan of <see cref="VerifyMode.Quick"/>.</summary>
    public VerifySampling Sampling { get; init; } = VerifySampling.Default;

    /// <summary>
    /// Optional diagnostic sink (one line per message): each CD-Text read (packs, bad CRCs, missing sequence numbers) and
    /// the CD-Text verdict, the outcome of the SET CD SPEED issued before the audio comparison and the read speed the
    /// drive then reports (page 2Ah).
    /// </summary>
    public Action<string>? Diagnostics { get; init; }

    /// <summary>Clock of the stall guard.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Wait primitive of the bounded ready-wait (<see cref="ReadyWaiter"/>) after NOT READY 02/04h.</summary>
    public Action<TimeSpan> Delay { get; init; } = Thread.Sleep;

    /// <summary>
    /// Timeout of the CD-Text read (READ TOC format 5). Right after a burn the drive may take longer than the usual
    /// query timeout to answer it (GU90N: a 10 s timeout without sense data).
    /// </summary>
    public static readonly TimeSpan CdTextReadTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    /// <remarks>
    /// <para><see cref="VerifyReport.ReadOffsetSamples"/> is the combined write + read offset of this burn and drive, in
    /// stereo samples, with the <see cref="OffsetFinder"/> sign convention: read sample k equals image sample k + offset
    /// (positive = the drive returns audio later than requested). 0 when the disc is silent or no anchor matched.</para>
    /// <para>A track is OK when none of its sectors differs. Unreadable sectors (NOT READY, MEDIUM ERROR, HARDWARE
    /// ERROR or ABORTED COMMAND after a per-sector retry, a short transfer, or a READ CD that fails without sense data,
    /// e.g. a command timeout, which is not retried per sector) count as differing. C2 errors are reported per track
    /// (read sectors with at least one C2 flag) without failing the track on their own: the sample comparison is
    /// authoritative. If the drive rejects READ CD with C2 (sense key 5), C2 is disabled and the chunk is
    /// re-read without it.</para>
    /// <para>A lost disc aborts at once with <see cref="MediumLostException"/> (no per-sector retries): sense 02/3Ah is
    /// <see cref="MediumLostException.NoMedium"/>, unit attention 06/28h or 06/29h is
    /// <see cref="MediumLostException.MediumChanged"/>. NOT READY 02/04h waits for the drive (bounded,
    /// <see cref="ReadyWaiter"/>) and re-reads the chunk once; if that fails too the chunk is unreadable. No path
    /// reports a sector that was not read and compared as OK.</para>
    /// <para>CRC32 covers only the compared range of each track: the offset-corrected read samples, excluding |offset|
    /// samples at each disc extreme.</para>
    /// <para>Quick mode (<see cref="VerifyMode.Quick"/>) compares only the sectors of <see cref="Sampling"/>'s plan:
    /// only the READ CDs that cover them are issued (the offset search reads its own anchor windows first, wherever they
    /// are), with the same C2, retry, stall, lost-disc and cancellation handling; progress runs over the planned reads.
    /// A defect outside the planned sectors is not detected. CRC32 then covers only the compared sectors.
    /// <see cref="VerifyReport.SampledSectors"/> / <see cref="VerifyReport.TotalSectors"/> give the coverage.</para>
    /// </remarks>
    public VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image,
                               CdTextBlock? cdText, IProgress<BurnProgress> p, VerifyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(image);
        if (t.MaxTransferBytes < AudioBytes)
        {
            throw new OpticalException($"Transfer limit {t.MaxTransferBytes} is smaller than one CD-DA sector");
        }

        var dev = new MmcDevice(t);
        p?.Report(new BurnProgress(BurnPhase.Verifying, 0));

        ct.ThrowIfCancellationRequested();
        var tocOk = VerifyToc(dev, layout);

        ct.ThrowIfCancellationRequested();
        var cdRead = CdReadFeature(dev);
        var (text, textDetail) = VerifyCdText(dev, cdText, cdRead);

        ct.ThrowIfCancellationRequested();
        SetMaxReadSpeed(dev);

        ct.ThrowIfCancellationRequested();
        var c2 = cdRead is { } f && (f & 0x02) != 0 && t.MaxTransferBytes >= AudioBytes + C2Bytes;
        var reader = new AudioReader(dev, c2, Time, StallTimeout, MaxConsecutiveNoSenseFailures, Delay);

        var offset = FindOffset(reader, layout, image, p, ct) ?? 0;
        var total = VerifySampling.TrackSectors(layout);
        var plan = mode == VerifyMode.Quick ? Sampling.Plan(layout) : null;
        var sampled = plan?.Sum(r => r.Length) ?? total;
        if (plan is not null)
        {
            Diagnostics?.Invoke(string.Create(CultureInfo.InvariantCulture,
                $"Verify: quick mode, comparing {sampled} of {total} track sectors ({100.0 * sampled / Math.Max(1, total):0.#} %) in {plan.Count} windows"));
        }

        var tracks = CompareAudio(reader, layout, image, offset, plan, p, ct);

        p?.Report(new BurnProgress(BurnPhase.Verifying, 1));
        return new VerifyReport(tocOk, text, tracks, offset)
        {
            Mode = mode,
            CdTextDetail = textDetail,
            SampledSectors = sampled,
            TotalSectors = total,
        };
    }

    /// <summary>
    /// Full verification of every sector; same as
    /// <see cref="Verify(IMmcTransport, DiscLayout, IPcmImage, CdTextBlock?, IProgress{BurnProgress}, VerifyMode, CancellationToken)"/>
    /// with <see cref="VerifyMode.Full"/>.
    /// </summary>
    public VerifyReport Verify(IMmcTransport t, DiscLayout layout, IPcmImage image,
                               CdTextBlock? cdText, IProgress<BurnProgress> p, CancellationToken ct) =>
        Verify(t, layout, image, cdText, p, VerifyMode.Full, ct);

    // SET CD SPEED read = write = FFFFh (maximum) before the audio reads. Nothing else sets the read speed after the
    // burn and the reload; many drives otherwise extract CD-DA at a reduced default speed. Best effort: a drive that
    // rejects the command (or any other drive error) is only reported; the READ CDs that follow detect a lost disc.
    private void SetMaxReadSpeed(MmcDevice dev)
    {
        try
        {
            dev.SetCdSpeed(0xFFFF, 0xFFFF);
            Diagnostics?.Invoke("Verify: SET CD SPEED read=max (FFFFh) accepted");
        }
        catch (OpticalException ex)
        {
            Diagnostics?.Invoke($"Verify: SET CD SPEED read=max failed, verifying at the drive's current speed: {ex.Message}");
            return;
        }

        if (Diagnostics is null)
        {
            return;
        }

        try
        {
            // CD capabilities page 2Ah: bytes 8–9 maximum read speed, 14–15 current read speed (kB/s; obsolete since
            // MMC-5 but still filled by many drives).
            var p = dev.ModeSense(0x2A);
            if (p.Length < 16)
            {
                Diagnostics($"Verify: read speed unknown (page 2Ah too short, {p.Length} bytes)");
                return;
            }

            var max = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(8));
            var cur = BinaryPrimitives.ReadUInt16BigEndian(p.AsSpan(14));
            Diagnostics(string.Create(CultureInfo.InvariantCulture,
                $"Verify: read speed (page 2Ah) current {cur} kB/s ({cur / MediaInfoProvider.KBpsPerX:0.#}x), max {max} kB/s ({max / MediaInfoProvider.KBpsPerX:0.#}x)"));
        }
        catch (OpticalException ex)
        {
            Diagnostics($"Verify: read speed unknown (MODE SENSE 2Ah failed: {ex.Message})");
        }
    }

    private static bool VerifyToc(MmcDevice dev, DiscLayout layout)
    {
        byte[] toc;
        try
        {
            toc = dev.ReadToc(0, 1);
        }
        catch (OpticalException ex) when (ex.Sense is { Key: 6, Asc: 0x28 or 0x29 })
        {
            // A single unit attention (medium may have changed / reset) is expected right after a reload: clear it
            // with TEST UNIT READY and read once more. A second one means the disc really changed.
            try
            {
                dev.TestUnitReady();
            }
            catch (OpticalException)
            {
                // The retried READ TOC tells what is going on.
            }

            try
            {
                toc = dev.ReadToc(0, 1);
            }
            catch (OpticalException again)
            {
                ThrowIfMediumLost(again, "READ TOC");
                return false;
            }
        }
        catch (OpticalException ex)
        {
            ThrowIfMediumLost(ex, "READ TOC");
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

    /// <summary>Most READ TOC format 5 sent by the CD-Text check (<see cref="CdTextCheck.Reads"/>).</summary>
    public const int MaxCdTextReads = 3;

    /// <summary>Most entries of <see cref="CdTextCheck.Differences"/>; the last one says how many more were cut.</summary>
    public const int MaxCdTextDifferences = 20;

    // READ TOC format 5 up to MaxCdTextReads times. The packs of all reads are merged (CdTextPackMerger: per sequence
    // number the first pack with a valid CRC and a sane header), so a pack the drive returned with a bad CRC once is
    // recovered from another read. Reads stop as soon as the merged text matches, or when every expected sequence
    // number already has a usable pack (another read cannot change the merged packs then). The first read decides
    // NotVerifiable/Mismatch for an error or an empty reply as before; a later read that fails or comes back empty only
    // ends the retries (a lost disc still throws).
    private (CdTextVerify Result, CdTextCheck? Detail) VerifyCdText(MmcDevice dev, CdTextBlock? burned, byte? cdReadFeature)
    {
        if (burned is null || burned.Packs.IsEmpty)
        {
            return (CdTextVerify.Absent, null);
        }

        var burnedPacks = burned.Packs.Span;
        var expected = CdTextEncoder.Decode(burnedPacks);
        var expectedSeqs = new SortedSet<int>();
        for (var i = 0; i + CdTextEncoder.PackSize <= burnedPacks.Length; i += CdTextEncoder.PackSize)
        {
            expectedSeqs.Add(burnedPacks[i + 2]);
        }

        var merger = new CdTextPackMerger();
        IReadOnlyDictionary<(CdTextField, int track), string> actual = new Dictionary<(CdTextField, int), string>();
        var matches = false;
        for (var attempt = 1; attempt <= MaxCdTextReads; attempt++)
        {
            byte[] r;
            try
            {
                r = dev.ReadToc(5, 0, CdTextReadTimeout);
            }
            catch (OpticalException ex)
            {
                // ILLEGAL REQUEST (e.g. 24/00, 20/00), a timeout without sense or any other drive error: the drive
                // cannot read CD-Text. Not an error of the burn, and the audio verification still runs. Only a lost
                // disc ends the verification. On a retry it only ends the retries.
                ThrowIfMediumLost(ex, "READ TOC format 5");
                Diagnostics?.Invoke($"Verify: CD-Text read {attempt} failed: {ex.Message}");
                if (attempt == 1)
                {
                    return (CdTextVerify.NotVerifiable, null);
                }

                break;
            }

            // Format 5 response: 4-byte header (data length, reserved), then the raw 18-byte packs.
            var packs = CdTextPackMerger.Format5Packs(r);
            if (packs.Length < CdTextEncoder.PackSize)
            {
                Diagnostics?.Invoke(string.Create(CultureInfo.InvariantCulture,
                    $"Verify: CD-Text read {attempt}: empty reply ({r.Length} bytes)"));
                if (attempt == 1)
                {
                    // Empty or header-only reply: only meaningful if the drive claims it reads CD-Text (001Eh byte 4
                    // bit 0).
                    if (cdReadFeature is { } f && (f & 0x01) != 0)
                    {
                        var empty = new CdTextCheck(1, expectedSeqs.Count, 0, 0,
                            Differences(expected, new Dictionary<(CdTextField, int), string>()));
                        LogCdTextVerdict(CdTextVerify.Mismatch, empty);
                        return (CdTextVerify.Mismatch, empty);
                    }

                    Diagnostics?.Invoke("Verify: CD-Text not verifiable (empty reply, drive does not report CD-Text read support)");
                    return (CdTextVerify.NotVerifiable, null);
                }

                break;
            }

            var stats = merger.Add(packs);
            var missing = expectedSeqs.Except(stats.ValidSequences).ToList();
            Diagnostics?.Invoke(string.Create(CultureInfo.InvariantCulture,
                $"Verify: CD-Text read {attempt}: {r.Length} bytes, {stats.Packs} packs, {stats.BadCrc} bad CRC, {missing.Count} expected packs missing{SeqList(missing)}"));

            actual = merger.Decode();
            matches = SameText(expected, actual);
            if (matches || expectedSeqs.IsSubsetOf(merger.ValidSequences))
            {
                break;
            }
        }

        var valid = merger.ValidSequences.ToHashSet();
        var badCrc = merger.BadCrcSequences.ToHashSet();
        var check = new CdTextCheck(
            merger.Reads,
            expectedSeqs.Count,
            expectedSeqs.Count(valid.Contains),
            expectedSeqs.Count(badCrc.Contains),
            matches ? [] : Differences(expected, actual));
        var result = matches ? CdTextVerify.Ok : CdTextVerify.Mismatch;
        LogCdTextVerdict(result, check);
        return (result, check);
    }

    private void LogCdTextVerdict(CdTextVerify result, CdTextCheck c)
    {
        if (Diagnostics is null)
        {
            return;
        }

        var differences = c.Differences.Count == 0 ? string.Empty : "; differing: " + string.Join(", ", c.Differences);
        Diagnostics(string.Create(CultureInfo.InvariantCulture,
            $"Verify: CD-Text {result} after {c.Reads} read(s): {c.ValidPacks}/{c.ExpectedPacks} expected packs valid, {c.BadCrcPacks} only with bad CRC{differences}"));
    }

    private static string SeqList(List<int> seqs) => seqs.Count == 0
        ? string.Empty
        : " (seq " + string.Join(",", seqs.Take(MaxCdTextDifferences)) + (seqs.Count > MaxCdTextDifferences ? ",…" : string.Empty) + ")";

    private static bool SameText(IReadOnlyDictionary<(CdTextField, int track), string> expected,
                                 IReadOnlyDictionary<(CdTextField, int track), string> actual) =>
        expected.Count == actual.Count
        && expected.All(kv => actual.TryGetValue(kv.Key, out var v) && string.Equals(v, kv.Value, StringComparison.Ordinal));

    // Keys ("Title/0", "Performer/3"; track 0 = disc) missing from, extra in or different in `actual`, ordered by field
    // then track; at most MaxCdTextDifferences entries, the last one "+N more" when cut.
    internal static IReadOnlyList<string> Differences(IReadOnlyDictionary<(CdTextField, int track), string> expected,
                                                      IReadOnlyDictionary<(CdTextField, int track), string> actual)
    {
        var keys = expected.Keys.Union(actual.Keys)
            .Where(k => !expected.TryGetValue(k, out var e) || !actual.TryGetValue(k, out var a)
                        || !string.Equals(e, a, StringComparison.Ordinal))
            .OrderBy(k => k.Item1).ThenBy(k => k.track)
            .Select(k => string.Create(CultureInfo.InvariantCulture, $"{k.Item1}/{k.track}"))
            .ToList();
        if (keys.Count <= MaxCdTextDifferences)
        {
            return keys;
        }

        var cut = keys.Take(MaxCdTextDifferences - 1).ToList();
        cut.Add(string.Create(CultureInfo.InvariantCulture, $"+{keys.Count - cut.Count} more"));
        return cut;
    }

    private static void ThrowIfMediumLost(OpticalException ex, string what)
    {
        if (MediumLostException.From(ex.Sense, what) is { } lost)
        {
            throw lost;
        }
    }

    // GET CONFIGURATION, only feature 001Eh (CD Read): returns descriptor byte 4 (bit 0 CD-Text, bit 1 C2 Flags;
    // MMC-6 §5.3.20), or null if the drive does not report the feature.
    private static byte? CdReadFeature(MmcDevice dev)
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

    // Tries the first non-silent sample of the program area, then the first non-silent sample of each later track.
    private int? FindOffset(AudioReader reader, DiscLayout layout, IPcmImage image, IProgress<BurnProgress>? p,
                            CancellationToken ct)
    {
        var total = layout.LeadOutLba * SamplesPerSector;
        var anchor = FirstNonSilentSample(image, 0, total, ct);
        if (anchor < 0)
        {
            return null; // all silent: compared as silence, no offset
        }

        var tried = new HashSet<long>();
        foreach (var a in Candidates(layout, image, anchor, total, ct))
        {
            if (tried.Count >= MaxOffsetAnchors)
            {
                break;
            }

            if (tried.Add(a) && TryAnchor(reader, layout, image, a, tried.Count - 1, p, ct) is { } o)
            {
                return o;
            }
        }

        return null;
    }

    // The first anchor, then the first non-silent sample of each later track; computed lazily, so the image is scanned
    // only as far as the anchors actually tried.
    private static IEnumerable<long> Candidates(DiscLayout layout, IPcmImage image, long anchor, long total,
                                                CancellationToken ct)
    {
        yield return anchor;
        foreach (var tr in layout.Tracks)
        {
            var from = Math.Max(0, tr.Index0Lba) * SamplesPerSector;
            if (from > anchor)
            {
                var a = FirstNonSilentSample(image, from, Math.Min(total, tr.EndLba * SamplesPerSector), ct);
                if (a >= 0)
                {
                    yield return a;
                }
            }
        }
    }

    // `attempt` (0-based) places this anchor's heartbeat inside the search share of the progress.
    private int? TryAnchor(AudioReader reader, DiscLayout layout, IPcmImage image, long anchor, int attempt,
                           IProgress<BurnProgress>? p, CancellationToken ct)
    {
        var w = OffsetWindowSamples;

        // Window: the anchor's sector ± w samples, plus one sector of context before (preceding samples are part of
        // the match) and one sector of block after.
        var firstSector = Math.Max(0, anchor - w - SamplesPerSector) / SamplesPerSector;
        var endSector = Math.Min(layout.LeadOutLba,
                                 (anchor + w + 2 * SamplesPerSector + SamplesPerSector - 1) / SamplesPerSector);
        var sectors = (int)(endSector - firstSector);
        if (sectors <= 0)
        {
            return null;
        }

        var read = new byte[sectors * AudioBytes];
        var expected = new byte[read.Length];
        ReadImage(image, (firstSector + ImageLbaBase) * SamplesPerSector, expected);
        var unreadable = new bool[reader.ChunkSectors];
        for (var s = 0; s < sectors; s += reader.ChunkSectors)
        {
            ct.ThrowIfCancellationRequested();
            var n = Math.Min(reader.ChunkSectors, sectors - s);
            reader.Read(firstSector + s, n, wantC2: false, read.AsSpan(s * AudioBytes, n * AudioBytes), default,
                        unreadable, ct);
            var searched = (attempt + (double)(s + n) / sectors) / Math.Max(1, MaxOffsetAnchors);
            p?.Report(new BurnProgress(BurnPhase.Verifying, SearchShare * Math.Min(1, searched)));
            if (unreadable.AsSpan(0, n).Contains(true))
            {
                return null;
            }
        }

        var e = MemoryMarshal.Cast<byte, short>(expected.AsSpan());
        var rd = MemoryMarshal.Cast<byte, short>(read.AsSpan());
        var local = (int)(anchor - firstSector * SamplesPerSector);
        return OffsetFinder.Find(e, rd, w, local);
    }

    // Disc sample index (0 = LBA 0) of the first non-zero image sample in [from, to), or −1.
    private static long FirstNonSilentSample(IPcmImage image, long from, long to, CancellationToken ct)
    {
        var buf = new byte[64 * AudioBytes];
        for (var pos = from; pos < to; pos += buf.Length / 4)
        {
            ct.ThrowIfCancellationRequested();
            var n = image.Read(pos + ImageLbaBase * SamplesPerSector, buf);
            n = (int)Math.Min(n, (to - pos) * 4);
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

    // Read sector ranges that hold the expected sectors of `plan` once shifted by `offset` (read[k] == expected[k +
    // offset]), clipped to the disc and merged.
    internal static List<SectorRange> ReadRanges(IReadOnlyList<SectorRange> plan, int offset, long totalSectors) =>
        VerifySampling.Merge(plan.Select(r => new SectorRange(
            Math.Max(0, FloorDiv((r.Start * SamplesPerSector) - offset, SamplesPerSector)),
            Math.Min(totalSectors, -FloorDiv(-((r.End * SamplesPerSector) - offset), SamplesPerSector)))));

    private static long FloorDiv(long a, long b) => (a / b) - ((a % b) < 0 ? 1 : 0);

    // READ CD chunks (start, sectors) of at most `chunk` sectors over `ranges`, in order.
    private static IEnumerable<(long Lba, int N)> Chunks(List<SectorRange> ranges, int chunk)
    {
        foreach (var range in ranges)
        {
            for (var lba = range.Start; lba < range.End; lba += chunk)
            {
                yield return (lba, (int)Math.Min(chunk, range.End - lba));
            }
        }
    }

    // True when expected sector `sector` is in `plan` (sorted, merged); `hint` is the index found last (reads ascend).
    private static bool InPlan(IReadOnlyList<SectorRange> plan, long sector, ref int hint)
    {
        if (hint >= plan.Count || sector < plan[hint].Start)
        {
            hint = 0;
        }

        while (hint < plan.Count && plan[hint].End <= sector)
        {
            hint++;
        }

        return hint < plan.Count && sector >= plan[hint].Start;
    }

    // `plan` (expected sectors) null: every sector is read and compared.
    private static List<TrackVerify> CompareAudio(AudioReader reader, DiscLayout layout, IPcmImage image, int offset,
                                                  IReadOnlyList<SectorRange>? plan, IProgress<BurnProgress>? p,
                                                  CancellationToken ct)
    {
        var tracks = layout.Tracks;
        var acc = tracks.Select(_ => new TrackAcc()).ToArray();
        var totalSectors = layout.LeadOutLba;
        var total = totalSectors * SamplesPerSector;
        var abs = Math.Abs(offset);
        long compareFrom = abs, compareTo = total - abs; // disc sample range compared (expected positions)

        var chunk = reader.ChunkSectors;
        var read = new byte[chunk * AudioBytes];
        var flags = new byte[chunk * C2Bytes];
        var expected = new byte[chunk * AudioBytes];
        var unreadable = new bool[chunk];

        List<SectorRange> ranges = plan is null ? [new SectorRange(0, totalSectors)] : ReadRanges(plan, offset, totalSectors);
        var toRead = Math.Max(1, ranges.Sum(r => r.Length));
        long done = 0;
        var hint = 0;
        foreach (var (lba, n) in Chunks(ranges, chunk))
        {
            ct.ThrowIfCancellationRequested();
            var bytes = n * AudioBytes;
            reader.Read(lba, n, wantC2: true, read.AsSpan(0, bytes), flags.AsSpan(0, n * C2Bytes), unreadable, ct);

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
                if (ti >= 0 && (plan is null || InPlan(plan, sector, ref hint)))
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

            done += n;
            p?.Report(new BurnProgress(BurnPhase.Verifying, SearchShare + ((1 - SearchShare) * done / toRead)));
        }

        return tracks.Select((tr, i) => new TrackVerify(tr.Number, acc[i].Differing == 0, acc[i].Differing, acc[i].C2,
                                                         acc[i].Crc.GetCurrentHashAsUInt32())).ToList();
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

    /// <summary>READ CD in chunks bounded by the transfer limit, with one reusable buffer and per-sector retries.</summary>
    private sealed class AudioReader
    {
        private readonly MmcDevice _dev;
        private readonly byte[] _buf;
        private readonly TimeProvider _time;
        private readonly TimeSpan _stallTimeout;
        private readonly int _maxNoSense;
        private readonly Action<TimeSpan> _delay;
        private TimeSpan _failing; // time spent in failed READ CDs since the last successful one
        private int _noSense;      // consecutive failures without sense data

        public AudioReader(MmcDevice dev, bool c2, TimeProvider time, TimeSpan stallTimeout, int maxNoSense,
                           Action<TimeSpan> delay)
        {
            _dev = dev;
            _time = time;
            _delay = delay;
            _stallTimeout = stallTimeout;
            _maxNoSense = Math.Max(1, maxNoSense);
            C2 = c2;
            ChunkSectors = Math.Max(1, dev.Transport.MaxTransferBytes / (AudioBytes + (c2 ? C2Bytes : 0)));
            _buf = new byte[ChunkSectors * (AudioBytes + C2Bytes)];
        }

        /// <summary>Sectors per READ CD; fits the transfer limit with C2 if C2 was enabled at construction.</summary>
        public int ChunkSectors { get; }

        /// <summary>True while READ CD is issued with C2 error pointers.</summary>
        public bool C2 { get; private set; }

        /// <summary>
        /// Reads <paramref name="n"/> (≤ <see cref="ChunkSectors"/>) sectors from <paramref name="lba"/>: audio into
        /// <paramref name="audio"/> (n·2352), C2 pointers into <paramref name="c2Flags"/> (n·294, zero without C2; may
        /// be empty). A chunk that fails with sense key 2/3/4/0Bh or transfers short is re-read sector by sector;
        /// sectors that still fail or come back short are flagged in <paramref name="unreadable"/> and zeroed. A failure
        /// without sense data (command timeout, transport error) flags the rest of the chunk unreadable without
        /// per-sector retries: each retry could wait for the full command timeout. Sense key 5 with C2 disables C2 and
        /// re-reads without it. Other errors propagate. Throws <see cref="OpticalException"/> when the failed READ CDs
        /// since the last success exceed the stall timeout, or after too many consecutive failures without sense.
        /// A lost disc (02/3Ah, 06/28h, 06/29h) throws <see cref="MediumLostException"/> at once. NOT READY 02/04h
        /// waits for the drive (<see cref="ReadyWaiter"/>, bounded) and re-reads the chunk once; a second failure flags
        /// the rest of the chunk unreadable without per-sector retries.
        /// </summary>
        public void Read(long lba, int n, bool wantC2, Span<byte> audio, Span<byte> c2Flags, Span<bool> unreadable,
                         CancellationToken ct)
        {
            unreadable[..n].Clear();
            if (!c2Flags.IsEmpty)
            {
                c2Flags.Clear();
            }

            var useC2 = wantC2 && C2;
            var size = AudioBytes + (useC2 ? C2Bytes : 0);
            int got;
            var noRetries = false; // flag the rest of the chunk unreadable without per-sector retries
            var started = _time.GetTimestamp();
            try
            {
                got = ReadCd(lba, n, useC2, _buf);
                Succeeded();
            }
            catch (OpticalException ex) when (useC2 && ex.Sense is { Key: 5 })
            {
                C2 = false;
                Read(lba, n, wantC2, audio, c2Flags, unreadable, ct);
                return;
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 2, Asc: 0x04 })
            {
                // NOT READY (becoming ready, operation in progress…): wait for the drive, then read the chunk again.
                Failed(started, lba, ex);
                WaitUntilReady(lba, ct);
                started = _time.GetTimestamp();
                try
                {
                    got = ReadCd(lba, n, useC2, _buf);
                    Succeeded();
                }
                catch (OpticalException again) when (IsSectorFailure(again))
                {
                    Failed(started, lba, again);
                    got = 0;
                    noRetries = true;
                }
            }
            catch (OpticalException ex) when (IsSectorFailure(ex))
            {
                Failed(started, lba, ex);
                got = 0;
                noRetries = ex.Sense is null;
            }

            for (var s = Math.Min(got / size, n); s < n; s++)
            {
                ct.ThrowIfCancellationRequested();
                var sector = _buf.AsSpan(s * size, size);
                if (noRetries)
                {
                    unreadable[s] = true;
                }
                else
                {
                    var t0 = _time.GetTimestamp();
                    try
                    {
                        if (ReadCd(lba + s, 1, useC2, sector) < size)
                        {
                            unreadable[s] = true;
                        }

                        Succeeded();
                    }
                    catch (OpticalException ex) when (IsSectorFailure(ex))
                    {
                        Failed(t0, lba + s, ex);
                        unreadable[s] = true;
                        noRetries = ex.Sense is null;
                    }
                }

                if (unreadable[s])
                {
                    sector.Clear();
                }
            }

            for (var s = 0; s < n; s++)
            {
                _buf.AsSpan(s * size, AudioBytes).CopyTo(audio[(s * AudioBytes)..]);
                if (useC2 && !c2Flags.IsEmpty)
                {
                    _buf.AsSpan(s * size + AudioBytes, C2Bytes).CopyTo(c2Flags[(s * C2Bytes)..]);
                }
            }
        }

        // READ CD; a lost disc becomes a MediumLostException (never retried).
        private int ReadCd(long lba, int n, bool c2, Span<byte> dest)
        {
            try
            {
                return _dev.ReadCd((int)lba, n, c2, dest);
            }
            catch (OpticalException ex) when (MediumLostException.From(ex.Sense, $"READ CD at LBA {lba}") is { } lost)
            {
                throw lost;
            }
        }

        // Bounded wait (ReadyWaiter, ~20 s) after NOT READY; no medium is a lost disc. A drive that stays not ready
        // makes ReadyWaiter throw, which ends the verification.
        private void WaitUntilReady(long lba, CancellationToken ct)
        {
            if (ReadyWaiter.Wait(_dev, _delay, ct) == ReadyState.NoMedium)
            {
                throw new MediumLostException(MediumLostException.NoMedium, string.Create(CultureInfo.InvariantCulture,
                    $"No disc in the drive (TEST UNIT READY after NOT READY at LBA {lba})."));
            }
        }

        private void Succeeded()
        {
            _failing = TimeSpan.Zero;
            _noSense = 0;
        }

        // Accounts a failed READ CD started at `started`; throws when the drive looks gone or stuck.
        private void Failed(long started, long lba, OpticalException ex)
        {
            _failing += _time.GetElapsedTime(started);
            _noSense = ex.Sense is null ? _noSense + 1 : 0;
            if (_noSense >= _maxNoSense)
            {
                throw new OpticalException(string.Create(CultureInfo.InvariantCulture,
                    $"Drive error: {_noSense} consecutive READ CD failures without sense data (last at LBA {lba}): {ex.Message}"));
            }

            if (_failing >= _stallTimeout)
            {
                throw new OpticalException(string.Create(CultureInfo.InvariantCulture,
                    $"Verification stalled: READ CD has kept failing for {_failing.TotalSeconds:0} s since the last success (last failure at LBA {lba})."));
            }
        }

        // NOT READY, MEDIUM ERROR, HARDWARE ERROR, ABORTED COMMAND.
        private static bool IsReadFailure(MmcSense? s) => s is { Key: 2 or 3 or 4 or 0x0B };

        // A failure that makes sectors unreadable (with or without sense data), never a lost disc.
        private static bool IsSectorFailure(OpticalException ex) =>
            ex is not MediumLostException && (IsReadFailure(ex.Sense) || ex.Sense is null);
    }

    private sealed class TrackAcc
    {
        public Crc32 Crc { get; } = new();

        public int Differing { get; set; }

        public int C2 { get; set; }

        public long LastBadSector { get; set; } = -1;
    }
}
