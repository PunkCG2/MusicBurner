using System.Text;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Read;
using MusicBurner.Optical.Verify;
using MusicBurner.Core.IO;

namespace MusicBurner.Optical.Rip;

/// <summary>
/// Rips a disc (CD rip design §5.2 steps 3–5, §6.1): the job's tracks in order, each read securely
/// (<see cref="SecureTrackRipper"/>) to a temporary PCM file, encoded to its <see cref="PartPath"/>
/// (<c>&lt;stem&gt;.part&lt;ext&gt;</c> in the same folder, e.g. <c>01 - Song.part.flac</c>), tagged there and renamed
/// to its final path (overwriting: the UI asked first). Writes the log (<see cref="RipLog"/>) whatever the outcome.
/// </summary>
/// <remarks>
/// <para>
/// SET CD SPEED read = FFFFh (maximum) before the first READ CD and after the last; a rejected command is not an
/// error. READ CD uses C2 error pointers when feature 001Eh reports them, as the verification does. No exclusive access
/// is taken.
/// </para>
/// <para>
/// The temporary file keeps the audio extension because the tagger (TagLib#) picks the file type by extension. So a
/// crash (process killed, power loss) can leave <c>*.part.flac</c> / <c>*.part.mp3</c> files that look like audio:
/// they are incomplete or untagged and are never renamed.
/// </para>
/// <para>
/// Stop (cancellation) gives <see cref="RipOutcome.Cancelled"/>, a lost disc (<see cref="MediumLostException"/>)
/// <see cref="RipOutcome.DiscLost"/>, any other error <see cref="RipOutcome.Failed"/> with its message; an invalid job
/// (a data track, invalid encoding settings) is <see cref="RipOutcome.Failed"/> before any drive command. In all cases
/// the track in progress leaves nothing behind (its temporary PCM file and its part file are deleted), the tracks
/// already finished are kept and the log is written. Encoding is not overlapped with the next track's reads (design §9:
/// FLAC and LAME encode far faster than the secure read), so nothing else is ever in progress.
/// </para>
/// </remarks>
public sealed class RipSession(MmcDevice dev, IAudioEncoderFactory encoders, IRipTagger tagger, TimeProvider? time = null)
{
    private const int MaxSpeed = 0xFFFF;
    private const int EncodeBufferBytes = 1 << 16; // a multiple of 4 (whole stereo frames)

    // Share of a track's progress given to each phase: read 1, read 2 (rereads stay at the end of read 2), encoding.
    private const double Read1Share = 0.45;
    private const double Read2Share = 0.45;

    private readonly MmcDevice _dev = dev ?? throw new ArgumentNullException(nameof(dev));
    private readonly IAudioEncoderFactory _encoders = encoders ?? throw new ArgumentNullException(nameof(encoders));
    private readonly IRipTagger _tagger = tagger ?? throw new ArgumentNullException(nameof(tagger));
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Stall guard of the reads (see <see cref="CdAudioReader"/>).</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>Consecutive READ CD failures without sense data that end the rip with a drive error.</summary>
    public int MaxConsecutiveNoSenseFailures { get; init; } = 3;

    /// <summary>Creates the temporary PCM file of a track (an empty file) and returns its path.</summary>
    internal Func<string> CreateTempFile { get; init; } = Path.GetTempFileName;

    /// <summary>Final paths of <paramref name="job"/> that already exist (the UI asks before overwriting them).</summary>
    public static IReadOnlyList<string> ExistingFiles(RipJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Tracks.Select(t => t.Path).Where(File.Exists).ToList();
    }

    /// <summary>
    /// Creates the album folder(s) of <paramref name="job"/> and checks a file can be written there, before any track
    /// is read: a read-only share, a folder without permission or a file in the way of a folder name would otherwise
    /// fail only after the first track was read twice. Null when writable; otherwise the error message. Never throws
    /// for those.
    /// </summary>
    public static string? CheckDestination(RipJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        foreach (var dir in job.Tracks.Select(t => Path.GetDirectoryName(Path.GetFullPath(t.Path))!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, $".musicburner-{Guid.NewGuid():N}.tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return ex.Message;
            }
        }

        return null;
    }

    /// <summary>
    /// Temporary name of a track file while it is encoded and tagged: <c>&lt;stem&gt;.part&lt;ext&gt;</c> in the same
    /// folder (<c>01 - Song.flac</c> → <c>01 - Song.part.flac</c>), so the tagger still sees the audio extension.
    /// </summary>
    public static string PartPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var name = Path.GetFileNameWithoutExtension(path) + ".part" + Path.GetExtension(path);
        var dir = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(dir) ? name : Path.Combine(dir, name);
    }

    /// <summary>Rips <paramref name="job"/>; never throws except for a null argument (see the outcome).</summary>
    public RipResult Run(RipJob job, IProgress<RipProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var start = _time.GetLocalNow().DateTime;
        if (Invalid(job) is { } invalid)
        {
            var error0 = WriteLog(job, [], RipOutcome.Failed, start, _time.GetLocalNow().DateTime, null, invalid);
            return new RipResult(RipOutcome.Failed, [], job.LogPath, error0);
        }

        var results = new List<RipTrackResult>();
        RipOutcome outcome;
        string? error = null;
        bool? c2 = null;
        CdAudioReader? reader = null;
        try
        {
            SetMaxSpeed();
            c2 = CdReadFeature.SupportsC2(CdReadFeature.Read(_dev), _dev.Transport);
            reader = new CdAudioReader(_dev, c2.Value, _time, StallTimeout, MaxConsecutiveNoSenseFailures,
                                       d => ct.WaitHandle.WaitOne(d), "Rip");
            var ripper = new SecureTrackRipper(reader, new RipReadOptions(job.OffsetSamples));
            var meter = new Meter(job, _time, progress);
            foreach (var track in job.Tracks)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(RipTrack(ripper, job, track, meter, ct));
            }

            outcome = RipOutcome.Completed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = RipOutcome.Cancelled;
        }
        catch (MediumLostException ex)
        {
            outcome = RipOutcome.DiscLost;
            error = ex.Message;
        }
#pragma warning disable CA1031 // any other failure ends the rip as Failed, with its message in the result and the log
        catch (Exception ex)
#pragma warning restore CA1031
        {
            outcome = RipOutcome.Failed;
            error = ex.Message;
        }

        RestoreSpeed();
        if (reader is not null)
        {
            c2 = reader.C2; // false when the drive rejected READ CD with C2 and the reader turned it off
        }

        var end = _time.GetLocalNow().DateTime;
        error = WriteLog(job, results, outcome, start, end, c2, error);
        return new RipResult(outcome, results, job.LogPath, error);
    }

    /// <summary>
    /// Writes the log of <paramref name="job"/> to <see cref="RipJob.LogPath"/> (UTF-8, creating its folder). Returns
    /// <paramref name="error"/>, with the reason appended when the log could not be written.
    /// </summary>
    internal static string? WriteLog(RipJob job, IReadOnlyList<RipTrackResult> results, RipOutcome outcome,
                                     DateTime start, DateTime end, bool? c2, string? error)
    {
        try
        {
            var dir = Path.GetDirectoryName(job.LogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(job.LogPath, RipLog.Format(job, results, outcome, start, end, c2, error),
                              new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            var note = "The rip log could not be written: " + ex.Message;
            return error is null ? note : error + " " + note;
        }
    }

    private RipTrackResult RipTrack(SecureTrackRipper ripper, RipJob job, RipTrackJob track, Meter meter,
                                    CancellationToken ct)
    {
        var n = track.Track.Number;
        var part = PartPath(track.Path);
        string? temp = null;
        FileStream? pcm = null;
        RipTrackResult result;
        try
        {
            meter.Report(n, RipTrackState.Reading1, 0);
            temp = CreateTempFile();
            pcm = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, EncodeBufferBytes,
                                 FileOptions.DeleteOnClose);
            result = ripper.Rip(job.Toc, track.Track, pcm, new TrackProgress(meter, n), ct);
            ct.ThrowIfCancellationRequested();

            meter.Report(n, RipTrackState.Encoding, Read1Share + Read2Share);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(track.Path))!);
            Encode(pcm, part, job.Encode, meter, n, ct);
            pcm.Dispose();
            pcm = null;
            QuietFile.TryDelete(temp); // Best effort: the original failure matters more.
            temp = null;

            _tagger.Write(part, track.Tags);
            File.Move(part, track.Path, overwrite: true);
        }
        catch
        {
            // Nothing of the track in progress is left behind; only then is it reported stopped.
            pcm?.Dispose();
            if (temp is not null)
            {
                QuietFile.TryDelete(temp); // Best effort: the original failure matters more.
            }

            QuietFile.TryDelete(part);
            meter.Report(n, RipTrackState.Cancelled, meter.LastFraction(n));
            throw;
        }

        meter.Done(n, track.Track, result.Suspect);
        return result;
    }

    // Encodes the whole PCM file to `part`; the encoder is disposed (its file closed) before any exception leaves.
    private void Encode(FileStream pcm, string part, EncodeSettings settings, Meter meter, int track,
                        CancellationToken ct)
    {
        var total = pcm.Length;
        pcm.Position = 0;
        var buf = new byte[EncodeBufferBytes];
        using var encoder = _encoders.Create(part, settings);
        long done = 0;
        int got;
        while ((got = pcm.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            encoder.Write(buf.AsSpan(0, got));
            done += got;
            meter.Report(track, RipTrackState.Encoding,
                         Read1Share + Read2Share + (1 - Read1Share - Read2Share) * done / Math.Max(1, total));
        }

        ct.ThrowIfCancellationRequested();
        encoder.Finish();
    }

    private void SetMaxSpeed()
    {
        try
        {
            _dev.SetCdSpeed(MaxSpeed, MaxSpeed);
        }
        catch (OpticalException)
        {
            // Best effort: a drive that rejects SET CD SPEED reads at its own speed; a lost disc shows in the reads.
        }
    }

    // SET CD SPEED after the work is done: nothing may escape (a lost device can throw other than OpticalException).
    private void RestoreSpeed()
    {
        try
        {
            _dev.SetCdSpeed(MaxSpeed, MaxSpeed);
        }
#pragma warning disable CA1031 // best effort: the rip's outcome is already decided
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // Why the job cannot be ripped, or null.
    private static string? Invalid(RipJob job)
    {
        if (job.Tracks.Any(t => !t.Track.IsAudio || t.Track.EndLba < t.Track.StartLba))
        {
            return "Every track of a rip must be an audio track.";
        }

        try
        {
            job.Encode.Validated();
            return null;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return ex.Message;
        }
    }

    // Maps the ripper's phases onto the track's progress.
    private sealed class TrackProgress(Meter meter, int track) : IProgress<RipTrackProgress>
    {
        public void Report(RipTrackProgress value)
        {
            var (state, fraction) = value.Phase switch
            {
                RipPhase.Read1 => (RipTrackState.Reading1, Read1Share * value.Fraction),
                RipPhase.Read2 => (RipTrackState.Reading2, Read1Share + Read2Share * value.Fraction),
                _ => (RipTrackState.Rereading, Read1Share + Read2Share),
            };
            meter.Report(track, state, fraction);
        }
    }

    // Disc-wide progress by sectors, with an estimate of the time left; repeated reports of the same state are thinned.
    private sealed class Meter
    {
        private const double MinStep = 0.005;
        private const double MinFractionForEstimate = 0.01;

        private readonly IProgress<RipProgress>? _progress;
        private readonly TimeProvider _time;
        private readonly long _started;
        private readonly double _total;
        private readonly Dictionary<int, long> _sectors;
        private long _done;
        private int _lastTrack = -1;
        private RipTrackState _lastState;
        private double _lastFraction;

        public Meter(RipJob job, TimeProvider time, IProgress<RipProgress>? progress)
        {
            _progress = progress;
            _time = time;
            _started = time.GetTimestamp();
            _sectors = job.Tracks.ToDictionary(t => t.Track.Number, t => t.Track.EndLba - t.Track.StartLba);
            _total = Math.Max(1, _sectors.Values.Sum());
        }

        public double LastFraction(int track) => track == _lastTrack ? _lastFraction : 0;

        public void Report(int track, RipTrackState state, double fraction)
        {
            // Never backwards within a track (the disc fraction follows: finished sectors only grow).
            if (track == _lastTrack)
            {
                fraction = Math.Max(fraction, _lastFraction);
            }

            if (track == _lastTrack && state == _lastState && fraction < 1 && fraction - _lastFraction < MinStep)
            {
                return;
            }

            _lastTrack = track;
            _lastState = state;
            _lastFraction = fraction;
            Send(track, state, fraction, (_done + _sectors.GetValueOrDefault(track) * fraction) / _total);
        }

        public void Done(int track, TocTrack toc, bool suspect)
        {
            _done += toc.EndLba - toc.StartLba;
            _lastTrack = track;
            _lastState = suspect ? RipTrackState.Suspect : RipTrackState.Matched;
            _lastFraction = 1;
            Send(track, _lastState, 1, Math.Min(1, _done / _total));
        }

        private void Send(int track, RipTrackState state, double fraction, double disc)
        {
            if (_progress is null)
            {
                return;
            }

            TimeSpan? remaining = null;
            if (disc >= MinFractionForEstimate)
            {
                var elapsed = _time.GetElapsedTime(_started);
                remaining = TimeSpan.FromTicks((long)(elapsed.Ticks * (1 - disc) / disc));
            }

            _progress.Report(new RipProgress(track, state, fraction, disc, remaining));
        }
    }
}
