using System.IO.Hashing;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Read;

namespace MusicBurner.Optical.Rip;

/// <summary>
/// Secure read of one audio track (CD rip design §6.2): offset-corrected range, two passes compared block by block
/// (CRC32), rereads of the blocks that differ, drive-cache flushes before rereads and before the second pass of a short
/// track. A block is one READ CD of <see cref="CdAudioReader.ChunkSectors"/>.
/// </summary>
/// <remarks>
/// <para>
/// Read 1 keeps only a CRC32 per block (and whether it had C2 flags or unreadable sectors). Read 2 writes the audio and
/// compares. A block differs when the CRCs differ or either read had C2 flags or unreadable sectors. Differing blocks
/// are reread in rounds (at most <see cref="RipReadOptions.MaxRereads"/>), each round preceded by a cache flush; a
/// block resolves when a clean reread (no C2, nothing unreadable) has the CRC of any earlier read of it. A block still
/// unresolved keeps its last reread and makes the track suspect. Unreadable sectors are silence.
/// </para>
/// <para>
/// Cache flush: <see cref="RipReadOptions.CacheBustSectors"/> sectors read and discarded, inside [0, end of audio), at
/// least as many sectors away from every block about to be read. When the disc is too small for such a zone, the
/// flush reads the larger of the two stretches outside the blocks at the ends of the audio area ([0, first block) or
/// [last block end, end of audio)), at most CacheBustSectors long, as far from the blocks as possible; when both are
/// empty there is no flush. Either way the flush is incomplete: the cache may still hold the blocks, so a match could
/// come from it, and the track is marked suspect (<see cref="RipTrackResult.CacheFlushIncomplete"/>). Flush reads go
/// through the reader like any block (with C2 when enabled); their data, flags and unreadable sectors are discarded.
/// CacheBustSectors = 0 disables the flush and is not reported as incomplete.
/// </para>
/// <para>
/// Match partners: a read with unreadable sectors (zero-filled by <see cref="CdAudioReader"/>) is never a match partner,
/// so a later clean read of zeros cannot confirm fabricated silence. A read with C2 flags but identical bytes can be.
/// </para>
/// <para>
/// Offset: file sample <c>i</c> = drive sample <c>StartLba·588 + i + offset</c>. Drive samples outside [0, end of
/// audio) — end of audio being the EndLba of the last audio track — are written as zeros and never read.
/// </para>
/// </remarks>
public sealed class SecureTrackRipper(CdAudioReader reader, RipReadOptions options)
{
    private const int SamplesPerSector = 588;
    private const int BytesPerSample = 4;
    private const int Audio = CdAudioReader.AudioBytes;
    private const int C2Bytes = CdAudioReader.C2Bytes;

    private readonly int _chunk = reader.ChunkSectors;
    private byte[] _audio = [];
    private byte[] _c2 = [];
    private bool[] _unreadable = [];

    /// <summary>
    /// Reads <paramref name="track"/> of <paramref name="toc"/> into <paramref name="pcmOut"/> from its current position:
    /// exactly (EndLba − StartLba)·2352 bytes of offset-corrected audio, leaving the stream at their end.
    /// <paramref name="pcmOut"/> must be seekable, readable and writable (resolved blocks are rewritten in place and the
    /// final CRC32 is computed from the stream when any was). <see cref="MediumLostException"/> and the reader's stall
    /// errors propagate; cancellation throws <see cref="OperationCanceledException"/>. After an exception or a
    /// cancellation <paramref name="pcmOut"/> is partly written (and its position undefined): the caller must discard it.
    /// </summary>
    public RipTrackResult Rip(DiscToc toc, TocTrack track, Stream pcmOut, IProgress<RipTrackProgress>? progress,
                              CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(pcmOut);
        if (!pcmOut.CanSeek || !pcmOut.CanRead || !pcmOut.CanWrite)
        {
            throw new ArgumentException("The PCM stream must be seekable, readable and writable.", nameof(pcmOut));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxRereads, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.CacheBustSectors, nameof(options));
        if (!track.IsAudio || track.EndLba < track.StartLba)
        {
            throw new ArgumentException($"Track {track.Number} is not an audio track.", nameof(track));
        }

        var audioEnd = toc.AudioTracks[^1].EndLba;
        _audio = new byte[_chunk * Audio];
        _c2 = new byte[_chunk * C2Bytes];
        _unreadable = new bool[_chunk];

        var plan = new Plan(track, options.OffsetSamples, audioEnd, pcmOut.Position, _chunk);
        var blocks = plan.Blocks;

        // Read 1: CRC32 per block only.
        var crc1 = new uint[blocks];
        var flagged1 = new bool[blocks];
        var unreadable1 = new bool[blocks];
        for (var b = 0; b < blocks; b++)
        {
            ct.ThrowIfCancellationRequested();
            var (lba, n) = plan.Block(b);
            ReadBlock(lba, n, ct);
            crc1[b] = Crc32.HashToUInt32(_audio.AsSpan(0, n * Audio));
            flagged1[b] = Flagged(n);
            unreadable1[b] = AnyUnreadable(n);
            progress?.Report(new RipTrackProgress(RipPhase.Read1, 0, (b + 1.0) / blocks));
        }

        var flushIncomplete = false;

        // Read 2: written and compared. A short track could still be in the drive cache from read 1.
        if (blocks > 0 && track.EndLba - track.StartLba < options.CacheBustSectors)
        {
            flushIncomplete |= !BustCache([(plan.FirstSector, plan.LastSector)], audioEnd, ct);
        }

        var crc = new Crc32();
        var differing = new List<BlockState>();
        WriteZeros(pcmOut, plan.LeadingZeroBytes, crc);
        for (var b = 0; b < blocks; b++)
        {
            ct.ThrowIfCancellationRequested();
            var (lba, n) = plan.Block(b);
            ReadBlock(lba, n, ct);
            var bytes = _audio.AsSpan(0, n * Audio);
            var crc2 = Crc32.HashToUInt32(bytes);
            var flagged2 = Flagged(n);
            var (src, len) = plan.Clip(b);
            pcmOut.Write(bytes.Slice(src, len));
            crc.Append(bytes.Slice(src, len));
            if (crc2 != crc1[b] || flagged1[b] || flagged2)
            {
                var state = new BlockState(b, lba, n);
                state.Add(crc1[b], unreadable1[b]);
                state.Add(crc2, AnyUnreadable(n), SectorCrcs(n), _unreadable, _c2);
                differing.Add(state);
            }

            progress?.Report(new RipTrackProgress(RipPhase.Read2, 0, (b + 1.0) / blocks));
        }

        WriteZeros(pcmOut, plan.TotalBytes - (pcmOut.Position - plan.Origin), crc);

        // Rereads, in rounds over the blocks still unresolved, each round after a cache flush.
        var rereads = 0;
        for (var attempt = 1; attempt <= options.MaxRereads; attempt++)
        {
            var pending = differing.Where(s => !s.Resolved).ToList();
            if (pending.Count == 0)
            {
                break;
            }

            flushIncomplete |= !BustCache(pending.Select(s => (s.Lba, s.Lba + s.Sectors)).ToList(), audioEnd, ct);
            for (var i = 0; i < pending.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var s = pending[i];
                ReadBlock(s.Lba, s.Sectors, ct);
                rereads++;
                var bytes = _audio.AsSpan(0, s.Sectors * Audio);
                var h = Crc32.HashToUInt32(bytes);
                var match = !Flagged(s.Sectors) && s.Partners.Contains(h);
                s.Add(h, AnyUnreadable(s.Sectors), SectorCrcs(s.Sectors), _unreadable, _c2);
                if (match || attempt == options.MaxRereads)
                {
                    var (src, len) = plan.Clip(s.Index);
                    pcmOut.Position = plan.OutputPosition(s.Index);
                    pcmOut.Write(bytes.Slice(src, len));
                    s.Rewritten = true;
                    s.Resolved = match;
                }

                progress?.Report(new RipTrackProgress(RipPhase.Reread, attempt, (i + 1.0) / pending.Count));
            }
        }

        var end = plan.Origin + plan.TotalBytes;
        uint final;
        if (differing.Any(s => s.Rewritten))
        {
            final = HashStream(pcmOut, plan.Origin, plan.TotalBytes, ct);
        }
        else
        {
            final = crc.GetCurrentHashAsUInt32();
        }

        pcmOut.Position = end;

        var unresolved = differing.Where(s => !s.Resolved).ToList();
        return new RipTrackResult(
            track.Number,
            Suspect: unresolved.Count > 0 || flushIncomplete,
            ResolvedBlocks: differing.Count - unresolved.Count,
            UnresolvedBlocks: unresolved.Count,
            UnreadableSectors: unresolved.Sum(s => s.LastUnreadable.Count(u => u)),
            C2Sectors: unresolved.Sum(s => s.LastC2.Count(c => c)),
            SuspectLbas: unresolved.SelectMany(s => s.SuspectLbas()).Order().ToList(),
            Crc32: final,
            Rereads: rereads,
            CacheFlushIncomplete: flushIncomplete);
    }

    /// <summary>
    /// Zone to read to flush the drive cache before reading <paramref name="blocks"/> again: <paramref name="length"/>
    /// sectors inside [0, <paramref name="audioEnd"/>) at least <paramref name="length"/> sectors away from every block,
    /// the nearest such zone; else the larger of [0, first block) and [last block end, end of audio), at most
    /// <paramref name="length"/> long and as far from the blocks as possible; empty when neither exists.
    /// <c>Full</c> is true when the zone meets the guarantee (length and distance), or when the flush is disabled.
    /// </summary>
    internal static (long Start, long End, bool Full) FarZone(IReadOnlyList<(long Start, long End)> blocks, long audioEnd, int length)
    {
        if (length <= 0 || blocks.Count == 0)
        {
            return (0, 0, true);
        }

        var gap = length;
        var candidates = new List<long> { 0, audioEnd - length };
        foreach (var (s, e) in blocks)
        {
            candidates.Add(e + gap);
            candidates.Add(s - gap - length);
        }

        long? best = null;
        var bestDistance = long.MaxValue;
        foreach (var z in candidates)
        {
            if (z < 0 || z + length > audioEnd)
            {
                continue;
            }

            var distance = long.MaxValue;
            foreach (var (s, e) in blocks)
            {
                var d = z >= e ? z - e : s - (z + length);
                distance = Math.Min(distance, d);
            }

            if (distance >= gap && distance < bestDistance)
            {
                best = z;
                bestDistance = distance;
            }
        }

        if (best is { } start)
        {
            return (start, start + length, true);
        }

        var first = blocks.Min(b => b.Start);
        var last = blocks.Max(b => b.End);
        var front = (Start: 0L, End: Math.Clamp(first, 0, length));
        var back = (Start: Math.Max(last, audioEnd - length), End: audioEnd);
        if (back.End - back.Start <= 0 && front.End <= 0)
        {
            return (0, 0, false);
        }

        var zone = back.End - back.Start >= front.End - front.Start ? back : front;
        return (zone.Start, zone.End, false);
    }

    // Reads and discards the flush zone for `blocks` (read like any block, C2 included; flags and unreadable sectors
    // ignored). Returns false when no zone meeting the length and distance guarantee fit.
    private bool BustCache(IReadOnlyList<(long Start, long End)> blocks, long audioEnd, CancellationToken ct)
    {
        var (start, end, full) = FarZone(blocks, audioEnd, options.CacheBustSectors);
        for (var lba = start; lba < end; lba += _chunk)
        {
            ct.ThrowIfCancellationRequested();
            ReadBlock(lba, (int)Math.Min(_chunk, end - lba), ct);
        }

        return full;
    }

    private void ReadBlock(long lba, int n, CancellationToken ct) =>
        reader.Read(lba, n, wantC2: true, _audio.AsSpan(0, n * Audio), _c2.AsSpan(0, n * C2Bytes), _unreadable, ct);

    // True when any of the first n sectors of the last read is unreadable or has C2 flags.
    private bool Flagged(int n)
    {
        for (var s = 0; s < n; s++)
        {
            if (_unreadable[s] || HasC2(_c2, s))
            {
                return true;
            }
        }

        return false;
    }

    private bool AnyUnreadable(int n) => _unreadable.AsSpan(0, n).Contains(true);

    private static bool HasC2(byte[] c2, int sector) => c2.AsSpan(sector * C2Bytes, C2Bytes).ContainsAnyExcept((byte)0);

    private uint[] SectorCrcs(int n)
    {
        var r = new uint[n];
        for (var s = 0; s < n; s++)
        {
            r[s] = Crc32.HashToUInt32(_audio.AsSpan(s * Audio, Audio));
        }

        return r;
    }

    private static void WriteZeros(Stream s, long count, Crc32 crc)
    {
        Span<byte> zeros = stackalloc byte[4096];
        zeros.Clear();
        while (count > 0)
        {
            var n = (int)Math.Min(count, zeros.Length);
            s.Write(zeros[..n]);
            crc.Append(zeros[..n]);
            count -= n;
        }
    }

    private static uint HashStream(Stream s, long origin, long length, CancellationToken ct)
    {
        var crc = new Crc32();
        var buf = new byte[1 << 16];
        s.Position = origin;
        while (length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var n = s.Read(buf, 0, (int)Math.Min(buf.Length, length));
            if (n <= 0)
            {
                throw new EndOfStreamException("The PCM stream is shorter than the track.");
            }

            crc.Append(buf.AsSpan(0, n));
            length -= n;
        }

        return crc.GetCurrentHashAsUInt32();
    }

    // Mapping between the drive sectors read and the bytes of the track file.
    private sealed class Plan
    {
        private readonly long _firstDriveSample; // drive sample of file sample 0
        private readonly int _chunk;

        public Plan(TocTrack track, int offset, long audioEnd, long origin, int chunk)
        {
            _chunk = chunk;
            Origin = origin;
            var samples = (track.EndLba - track.StartLba) * SamplesPerSector;
            TotalBytes = samples * BytesPerSample;
            _firstDriveSample = track.StartLba * SamplesPerSector + offset;
            var lo = Math.Max(_firstDriveSample, 0);
            var hi = Math.Min(_firstDriveSample + samples, audioEnd * SamplesPerSector);
            if (hi > lo)
            {
                FirstSector = lo / SamplesPerSector;
                LastSector = (hi + SamplesPerSector - 1) / SamplesPerSector;
            }

            Blocks = (int)((LastSector - FirstSector + chunk - 1) / chunk);
            LeadingZeroBytes = Blocks == 0 ? TotalBytes : Math.Clamp(ByteOf(FirstSector), 0, TotalBytes);
        }

        public long Origin { get; }

        public long TotalBytes { get; }

        public long FirstSector { get; }

        public long LastSector { get; } // exclusive

        public int Blocks { get; }

        public long LeadingZeroBytes { get; }

        public (long Lba, int Sectors) Block(int b)
        {
            var lba = FirstSector + (long)b * _chunk;
            return (lba, (int)Math.Min(_chunk, LastSector - lba));
        }

        // Part of block b's audio that lands in the file: offset in the block's bytes and length.
        public (int Src, int Len) Clip(int b)
        {
            var (lba, n) = Block(b);
            var start = ByteOf(lba);
            var from = Math.Clamp(start, 0, TotalBytes);
            var to = Math.Clamp(ByteOf(lba + n), 0, TotalBytes);
            return ((int)(from - start), (int)Math.Max(0, to - from));
        }

        public long OutputPosition(int b) => Origin + Math.Clamp(ByteOf(Block(b).Lba), 0, TotalBytes);

        // File byte position of the start of drive sector `lba` (may fall outside the file).
        private long ByteOf(long lba) => (lba * SamplesPerSector - _firstDriveSample) * BytesPerSample;
    }

    // A block that differed between the passes, with what is known of its reads since read 2.
    private sealed class BlockState(int index, long lba, int sectors)
    {
        private readonly List<uint[]> _sectorCrcs = [];

        public int Index { get; } = index;

        public long Lba { get; } = lba;

        public int Sectors { get; } = sectors;

        // CRC32s of earlier reads without unreadable sectors: the reads a clean reread may match.
        public List<uint> Partners { get; } = [];

        public bool[] LastUnreadable { get; private set; } = [];

        public bool[] LastC2 { get; private set; } = [];

        public bool Resolved { get; set; }

        public bool Rewritten { get; set; }

        // Read 1: only its CRC32 is known.
        public void Add(uint hash, bool hadUnreadable)
        {
            if (!hadUnreadable)
            {
                Partners.Add(hash);
            }
        }

        public void Add(uint hash, bool hadUnreadable, uint[] sectorCrcs, bool[] unreadable, byte[] c2)
        {
            Add(hash, hadUnreadable);
            _sectorCrcs.Add(sectorCrcs);
            LastUnreadable = unreadable.AsSpan(0, Sectors).ToArray();
            LastC2 = Enumerable.Range(0, Sectors).Select(s => HasC2(c2, s)).ToArray();
        }

        // Sectors flagged in the audio kept, or whose data changed between reads; all when none stands out.
        public IEnumerable<long> SuspectLbas()
        {
            var r = new List<long>();
            for (var s = 0; s < Sectors; s++)
            {
                var changed = _sectorCrcs.Any(c => c[s] != _sectorCrcs[0][s]);
                if (changed || LastUnreadable[s] || LastC2[s])
                {
                    r.Add(Lba + s);
                }
            }

            return r.Count > 0 ? r : Enumerable.Range(0, Sectors).Select(s => Lba + s);
        }
    }
}
