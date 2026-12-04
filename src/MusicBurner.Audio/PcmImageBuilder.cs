using System.Buffers.Binary;
using FFmpeg.AutoGen;
using Microsoft.Win32.SafeHandles;
using MusicBurner.Audio.Loudness;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;

namespace MusicBurner.Audio;

/// <summary>Options of the audio pipeline.</summary>
/// <param name="Mode">ReplayGain mode (spec §8.6); Off by default.</param>
public sealed record PipelineOptions(ReplayGainMode Mode = ReplayGainMode.Off);

/// <summary>
/// Builds the full-disc PCM image of a project (spec §8): decode, gapless trim, resample to
/// 44.1 kHz stereo, optional ReplayGain, TPDF dither to 16 bit, placed at the positions of the
/// <see cref="DiscLayout"/>. Everything not covered by track audio (pregap, initial silence,
/// pauses, sector padding) is digital silence.
/// </summary>
/// <remarks>
/// <para>Tracks are processed in <em>groups</em>: consecutive tracks with no pause between them,
/// the same decoder output format and the same path (bit-exact or processed). A group is one
/// continuous output stream with a single resampler and a single dither state, so the boundary
/// between its tracks gets no click (spec §8.8). Each group gets a fresh
/// <see cref="TpdfDither"/> seeded with <see cref="BurnProject.DitherSeed"/>.</para>
/// <para>Bit-exact path (spec §8.3): 16-bit 44.1 kHz stereo sources with no ReplayGain gain are
/// copied untouched. 16-bit 44.1 kHz mono sources are copied and duplicated, which is also
/// lossless.</para>
/// <para>ReplayGain: Album mode measures the whole disc as one album
/// (<see cref="R128Meter.AlbumLufs"/>) and ignores per-file album tags; Track mode uses the file's
/// <c>REPLAYGAIN_TRACK_GAIN</c> tag if present, else the measured loudness. The clamp always uses
/// the sample peak measured on the converted 44.1 kHz signal.</para>
/// </remarks>
public static class PcmImageBuilder
{
    /// <summary>Extension of the temporary image files.</summary>
    public const string ImageExtension = ".mbimg";

    private const int FramesPerSector = DiscLayoutBuilder.FramesPerSector;

    /// <summary>Disc length mismatch (in frames) tolerated between the project and the decoded audio.</summary>
    private const long LengthTolerance = FramesPerSector;

    /// <summary>Size in bytes of the image of <paramref name="l"/>: <c>(LeadOutLba + 150) · 588 · 4</c>.</summary>
    public static long RequiredBytes(DiscLayout l)
    {
        ArgumentNullException.ThrowIfNull(l);
        return TotalFrames(l) * FilePcmImage.BytesPerFrame;
    }

    /// <summary>
    /// Decodes every track of <paramref name="p"/> into a new image file in <paramref name="tempDir"/>.
    /// The returned image owns the file and deletes it on dispose.
    /// </summary>
    /// <exception cref="UnsupportedAudioException">A source cannot be decoded, or no longer matches the project.</exception>
    /// <exception cref="InsufficientDiskSpaceException">Not enough free space for the image.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; the partial file is deleted.</exception>
    public static FilePcmImage Build(BurnProject p, DiscLayout l, PipelineOptions o, string tempDir,
                                     IProgress<double>? pr, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(l);
        ArgumentNullException.ThrowIfNull(o);
        ArgumentException.ThrowIfNullOrEmpty(tempDir);
        Validate(p, l);

        var totalFrames = TotalFrames(l);
        var bytes = totalFrames * FilePcmImage.BytesPerFrame;
        Directory.CreateDirectory(tempDir);
        CheckFreeSpace(tempDir, bytes);

        var path = Path.Combine(Path.GetFullPath(tempDir), $"musicburner-{Guid.NewGuid():N}{ImageExtension}");
        var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
                                     FileOptions.DeleteOnClose, preallocationSize: bytes);
        try
        {
            RandomAccess.SetLength(handle, bytes); // Zero filled: every gap is digital silence.

            var progress = new ProgressTracker(pr, p.Tracks.Sum(t => t.SourceFrames) * (o.Mode == ReplayGainMode.Off ? 1 : 2));
            var gains = ComputeGainsDb(p, o.Mode, progress, ct);
            var writer = new ImageWriter(handle);
            foreach (var group in PlanGroups(p, l, gains))
            {
                RenderGroup(p, group, writer, progress, ct);
            }

            writer.Flush();
            progress.Complete();
            return new FilePcmImage(handle, path, totalFrames);
        }
        catch
        {
            handle.Dispose();
            FilePcmImage.TryDelete(path);
            throw;
        }
    }

    private static long TotalFrames(DiscLayout l) => (l.LeadOutLba + DiscLayoutBuilder.Track1PregapSectors) * FramesPerSector;

    private static void Validate(BurnProject p, DiscLayout l)
    {
        if (p.Tracks.Count != l.Tracks.Count)
        {
            throw new ArgumentException($"The layout has {l.Tracks.Count} tracks but the project has {p.Tracks.Count}.", nameof(l));
        }

        var total = TotalFrames(l);
        for (var i = 0; i < p.Tracks.Count; i++)
        {
            var frames = p.Tracks[i].SourceFrames;
            var offset = l.Tracks[i].AudioFrameOffset;
            if (frames < 0 || offset < 0 || offset + frames > total)
            {
                throw new ArgumentException($"Track {i + 1} does not fit in the layout (offset {offset}, {frames} frames, image {total} frames).", nameof(l));
            }
        }
    }

    private static void CheckFreeSpace(string tempDir, long bytes)
    {
        if (AvailableBytes(tempDir) is { } available && available < bytes)
        {
            throw new InsufficientDiskSpaceException(tempDir, bytes, available);
        }
    }

    /// <summary>
    /// Free bytes on the volume that holds <paramref name="directory"/>: the mounted volume whose
    /// root is the longest prefix of the full path (so folder mount points and Linux mounts count),
    /// falling back to the path root. Null when unknown (network share, ...): the writes will then
    /// report a full disk.
    /// </summary>
    internal static long? AvailableBytes(string directory)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            DriveInfo? best = null;
            var bestLength = -1;
            foreach (var drive in DriveInfo.GetDrives())
            {
                string root;
                try
                {
                    if (!drive.IsReady)
                    {
                        continue;
                    }

                    root = Path.TrimEndingDirectorySeparator(drive.RootDirectory.FullName) + Path.DirectorySeparatorChar;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (root.Length > bestLength && full.StartsWith(root, comparison))
                {
                    best = drive;
                    bestLength = root.Length;
                }
            }

            if (best is not null)
            {
                return best.AvailableFreeSpace;
            }

            var pathRoot = Path.GetPathRoot(full);
            return string.IsNullOrEmpty(pathRoot) ? null : new DriveInfo(pathRoot).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- ReplayGain

    private static unsafe double[] ComputeGainsDb(BurnProject p, ReplayGainMode mode, ProgressTracker progress, CancellationToken ct)
    {
        var n = p.Tracks.Count;
        var gains = new double[n];
        if (mode == ReplayGainMode.Off || n == 0)
        {
            return gains;
        }

        var meters = new R128Meter[n];
        var tagGains = new double?[n];
        for (var i = 0; i < n; i++)
        {
            using var decoder = TrackDecoder.Open(p.Tracks[i].SourcePath);
            using var converter = new FloatConverter(decoder);
            var meter = new R128Meter(AudioProbe.CdSampleRate);
            while (decoder.ReadFrame())
            {
                ct.ThrowIfCancellationRequested();
                var produced = converter.Convert(decoder.Frame);
                meter.Add(converter.Output);
                progress.Advance(produced);
            }

            while (converter.Flush() > 0)
            {
                meter.Add(converter.Output);
            }

            meters[i] = meter;
            if (mode == ReplayGainMode.Track
                && ReplayGainCalculator.TryParseGainTag(decoder.GetTag("REPLAYGAIN_TRACK_GAIN"), out var tag))
            {
                tagGains[i] = tag;
            }
        }

        if (mode == ReplayGainMode.Album)
        {
            var albumGain = ReplayGainCalculator.GainDb(
                ReplayGainMode.Album, R128Meter.AlbumLufs(meters), meters.Max(m => m.SamplePeak));
            Array.Fill(gains, albumGain);
            return gains;
        }

        for (var i = 0; i < n; i++)
        {
            gains[i] = ReplayGainCalculator.GainDb(
                ReplayGainMode.Track, meters[i].IntegratedLufs(), meters[i].SamplePeak, trackGainTag: tagGains[i]);
        }

        return gains;
    }

    // ---------------------------------------------------------------- Grouping

    /// <summary>A run of tracks rendered as one continuous stream.</summary>
    private sealed record Group(int First, int Count, SourceFormat Format, bool BitExact, long StartFrame,
                                long[] TrackEnds, float[] LinearGains);

    private static List<Group> PlanGroups(BurnProject p, DiscLayout l, double[] gainsDb)
    {
        var groups = new List<Group>();
        var start = 0;
        SourceFormat format = default;
        var bitExact = false;
        for (var i = 0; i < p.Tracks.Count; i++)
        {
            SourceFormat f;
            using (var decoder = TrackDecoder.Open(p.Tracks[i].SourcePath))
            {
                f = decoder.Format;
            }

            var exact = f.IsCdNative && gainsDb[i] == 0.0;
            var joins = i > 0
                && p.Tracks[i].PauseBeforeSectors == 0
                && l.Tracks[i].AudioFrameOffset == l.Tracks[i - 1].AudioFrameOffset + p.Tracks[i - 1].SourceFrames
                && f == format
                && exact == bitExact;
            if (i > 0 && !joins)
            {
                groups.Add(MakeGroup(p, l, gainsDb, start, i - start, format, bitExact));
                start = i;
            }

            format = f;
            bitExact = exact;
        }

        if (p.Tracks.Count > 0)
        {
            groups.Add(MakeGroup(p, l, gainsDb, start, p.Tracks.Count - start, format, bitExact));
        }

        return groups;
    }

    private static Group MakeGroup(BurnProject p, DiscLayout l, double[] gainsDb, int first, int count,
                                   SourceFormat format, bool bitExact)
    {
        var ends = new long[count];
        var linear = new float[count];
        long end = 0;
        for (var j = 0; j < count; j++)
        {
            end += p.Tracks[first + j].SourceFrames;
            ends[j] = end;
            linear[j] = (float)Math.Pow(10.0, gainsDb[first + j] / 20.0);
        }

        return new Group(first, count, format, bitExact, l.Tracks[first].AudioFrameOffset, ends, linear);
    }

    // ---------------------------------------------------------------- Rendering

    private static unsafe void RenderGroup(BurnProject p, Group g, ImageWriter writer, ProgressTracker progress,
                                           CancellationToken ct)
    {
        var total = g.TrackEnds[^1];
        var sink = new GroupSink(writer, g, new TpdfDither(p.DitherSeed));
        FloatConverter? converter = null;
        try
        {
            for (var j = 0; j < g.Count; j++)
            {
                var track = p.Tracks[g.First + j];
                using var decoder = TrackDecoder.Open(track.SourcePath);
                if (decoder.Format != g.Format)
                {
                    throw new UnsupportedAudioException(track.SourcePath, UnsupportedAudioReason.Format,
                        $"'{track.SourcePath}' changed while the disc image was being built.");
                }

                if (!g.BitExact)
                {
                    converter ??= new FloatConverter(decoder);
                    converter.CurrentPath = track.SourcePath;
                }

                while (decoder.ReadFrame())
                {
                    ct.ThrowIfCancellationRequested();
                    var frame = decoder.Frame;
                    if (converter is null)
                    {
                        sink.PutS16(frame);
                        progress.Advance(frame->nb_samples);
                    }
                    else
                    {
                        var produced = converter.Convert(frame);
                        sink.PutFloat(converter.Output);
                        progress.Advance(produced);
                    }
                }

                CheckTrackLength(track, decoder, g.BitExact);
            }

            if (converter is not null)
            {
                while (converter.Flush() > 0)
                {
                    sink.PutFloat(converter.Output);
                }
            }
        }
        finally
        {
            converter?.Dispose();
        }

        // Every track matched its SourceFrames; the resampler output can still differ by a few frames
        // (filter delay). Missing frames at the very end stay zero, extra ones are dropped.
        if (Math.Abs(sink.Produced - total) > (g.BitExact ? 0 : LengthTolerance))
        {
            var path = p.Tracks[g.First].SourcePath;
            throw new UnsupportedAudioException(path, UnsupportedAudioReason.Changed,
                $"The audio of tracks {g.First + 1}–{g.First + g.Count} produces {sink.Produced} frames " +
                $"but the project expects {total}; re-add the files.");
        }
    }

    /// <summary>
    /// A track must still decode to the length measured at import: exactly on the bit-exact path,
    /// within one sector when resampled. Otherwise the file changed and the layout is wrong.
    /// </summary>
    private static void CheckTrackLength(TrackItem track, TrackDecoder decoder, bool bitExact)
    {
        var actual = AudioProbe.To44k(decoder.DecodedFrames, decoder.SampleRate);
        if (Math.Abs(actual - track.SourceFrames) > (bitExact ? 0 : LengthTolerance))
        {
            throw new UnsupportedAudioException(track.SourcePath, UnsupportedAudioReason.Changed,
                $"'{track.SourcePath}' changed since import: it decodes to {actual} frames " +
                $"but the project expects {track.SourceFrames}; re-add the file.");
        }
    }

    /// <summary>Places the output stream of one group into the image, with per-track gain.</summary>
    private sealed class GroupSink(ImageWriter writer, Group group, TpdfDither dither)
    {
        private readonly long _total = group.TrackEnds[^1];
        private int _track;
        private bool _positioned;

        /// <summary>Frames produced by the decoders/resampler (including any beyond the group's length).</summary>
        public long Produced { get; private set; }

        public unsafe void PutS16(AVFrame* frame)
        {
            var n = frame->nb_samples;
            var writable = Begin(n);
            var stereo = frame->ch_layout.nb_channels == 2;
            var planar = frame->format == (int)AVSampleFormat.AV_SAMPLE_FMT_S16P;
            var left = (short*)frame->extended_data[0];
            var right = stereo && planar ? (short*)frame->extended_data[1] : left;
            for (var i = 0; i < writable; i++)
            {
                short l, r;
                if (!stereo)
                {
                    l = r = left[i];
                }
                else if (planar)
                {
                    l = left[i];
                    r = right[i];
                }
                else
                {
                    l = left[2 * i];
                    r = left[2 * i + 1];
                }

                writer.Put(l, r);
            }

            Produced += n;
        }

        public void PutFloat(ReadOnlySpan<float> interleaved)
        {
            var n = interleaved.Length / 2;
            var writable = Begin(n);
            for (var i = 0; i < writable; i++)
            {
                // Gain changes exactly at the layout's track boundary (group-relative frame).
                while (Produced + i >= group.TrackEnds[_track])
                {
                    _track++;
                }

                var gain = group.LinearGains[_track];
                writer.Put(dither.Quantize(interleaved[2 * i] * gain), dither.Quantize(interleaved[2 * i + 1] * gain));
            }

            Produced += n;
        }

        /// <summary>Positions the writer on first use; returns how many of <paramref name="n"/> frames fit in the group.</summary>
        private int Begin(int n)
        {
            if (!_positioned)
            {
                writer.Seek(group.StartFrame);
                _positioned = true;
            }

            return (int)Math.Clamp(_total - Produced, 0, n);
        }
    }

    /// <summary>Buffered sequential writer of s16le stereo frames at a frame position.</summary>
    private sealed class ImageWriter(SafeFileHandle handle)
    {
        private readonly byte[] _buffer = new byte[1 << 20];
        private int _fill;
        private long _fileOffset;

        public void Seek(long frame)
        {
            Flush();
            _fileOffset = frame * FilePcmImage.BytesPerFrame;
        }

        public void Put(short left, short right)
        {
            BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_fill), left);
            BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_fill + 2), right);
            _fill += 4;
            if (_fill == _buffer.Length)
            {
                Flush();
            }
        }

        public void Flush()
        {
            if (_fill == 0)
            {
                return;
            }

            RandomAccess.Write(handle, _buffer.AsSpan(0, _fill), _fileOffset);
            _fileOffset += _fill;
            _fill = 0;
        }
    }

    /// <summary>Reports progress in [0, 1], at most every 0.5 %.</summary>
    private sealed class ProgressTracker(IProgress<double>? progress, long totalUnits)
    {
        private long _done;
        private double _last = -1;

        public void Advance(long units)
        {
            if (progress is null || totalUnits <= 0)
            {
                return;
            }

            _done += units;
            var value = Math.Min(1.0, (double)_done / totalUnits);
            if (value - _last >= 0.005)
            {
                _last = value;
                progress.Report(value);
            }
        }

        public void Complete() => progress?.Report(1.0);
    }
}
