using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using MusicBurner.Audio.Native;

namespace MusicBurner.Audio;

/// <summary>Decoder output format of a source file; tracks with equal formats can share a resampler.</summary>
internal readonly record struct SourceFormat(AVSampleFormat SampleFormat, int SampleRate, int Channels, ulong LayoutMask)
{
    /// <summary>16-bit, 44.1 kHz, mono or stereo: can be copied to the image without processing.</summary>
    public bool IsCdNative =>
        SampleRate == 44100
        && Channels is 1 or 2
        && SampleFormat is AVSampleFormat.AV_SAMPLE_FMT_S16 or AVSampleFormat.AV_SAMPLE_FMT_S16P;
}

/// <summary>
/// Demuxes and decodes the audio stream of one file with FFmpeg (spec §8.1–8.2).
/// Gapless: the decoder receives <c>pkt_timebase</c> and FFmpeg applies the skip-samples side
/// data that the demuxer derives from a LAME/Xing header (encoder delay and padding).
/// </summary>
public sealed unsafe class TrackDecoder : IDisposable
{
    /// <summary>Lossy codecs whose files carry encoder delay/padding only when the container says so.</summary>
    private static readonly HashSet<string> PrimingCodecs = new(StringComparer.Ordinal)
    {
        "mp1", "mp2", "mp3", "wmav1", "wmav2", "wmapro",
    };

    /// <summary>Lossy decoders: isolated damaged frames are tolerated (up to this many).</summary>
    private const int MaxTolerableLossyErrors = 8;

    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private readonly int _streamIndex;
    private readonly bool _lossy;
    private bool _flushSent;
    private bool _finished;
    private int _lossyErrors;
    private int _pendingDamaged;

    private TrackDecoder(string path, AVFormatContext* format, AVCodecContext* codec, int streamIndex)
    {
        SourcePath = path;
        _format = format;
        _codec = codec;
        _streamIndex = streamIndex;
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
        if (_packet == null || _frame == null)
        {
            // Free only what this constructor allocated; Open still owns format and codec.
            var packet = _packet;
            var frame = _frame;
            ffmpeg.av_packet_free(&packet);
            ffmpeg.av_frame_free(&frame);
            throw new OutOfMemoryException($"FFmpeg could not allocate decoding buffers for '{path}'.");
        }

        var stream = format->streams[streamIndex];
        var par = stream->codecpar;
        Codec = ffmpeg.avcodec_get_name(par->codec_id) ?? "unknown";
        _lossy = PrimingCodecs.Contains(Codec);

        var layout = codec->ch_layout;
        Format = new SourceFormat(
            codec->sample_fmt,
            codec->sample_rate,
            layout.nb_channels,
            layout.order == AVChannelOrder.AV_CHANNEL_ORDER_NATIVE ? layout.u.mask : 0);

        BitsPerSample = par->bits_per_raw_sample > 0 ? par->bits_per_raw_sample
            : Codec.StartsWith("pcm_", StringComparison.Ordinal) && par->bits_per_coded_sample > 0 ? par->bits_per_coded_sample
            : ffmpeg.av_get_bytes_per_sample(codec->sample_fmt) * 8;

        if (!_lossy && stream->duration > 0 && stream->duration != ffmpeg.AV_NOPTS_VALUE
            && stream->time_base.num == 1 && stream->time_base.den == codec->sample_rate)
        {
            DeclaredFrames = stream->duration;
        }
    }

    /// <summary>Path of the source file.</summary>
    public string SourcePath { get; }

    /// <summary>FFmpeg codec name, e.g. "mp3", "flac", "pcm_s16le", "wmav2".</summary>
    public string Codec { get; }

    /// <summary>Stored bit depth when the container knows it, otherwise the decoder sample size.</summary>
    public int BitsPerSample { get; }

    /// <summary>Source sample rate in Hz.</summary>
    public int SampleRate => Format.SampleRate;

    /// <summary>Source channel count.</summary>
    public int Channels => Format.Channels;

    /// <summary>Frames (samples per channel) decoded so far, after gapless trimming.</summary>
    public long DecodedFrames { get; private set; }

    /// <summary>
    /// Damaged frames of a lossy file that the decoder skipped (tolerated up to a small limit).
    /// Errors after the last good frame (a cut-off final frame) are not counted.
    /// </summary>
    public int DamagedFrames { get; private set; }

    /// <summary>True once a packet carried skip-samples side data (LAME/Xing gapless info).</summary>
    public bool SawSkipSamples { get; private set; }

    /// <summary>
    /// True if the decoded length is sample exact: lossless/PCM formats always, lossy codecs only
    /// when the container supplied encoder delay/padding. Final only after the whole file was decoded.
    /// </summary>
    public bool HasGaplessInfo => !_lossy || SawSkipSamples;

    internal SourceFormat Format { get; }

    /// <summary>Length declared by a lossless container, checked against the decoded length.</summary>
    internal long? DeclaredFrames { get; }

    /// <summary>The frame returned by the last successful <see cref="ReadFrame"/>.</summary>
    internal AVFrame* Frame => _frame;

    /// <summary>Channel layout of the decoder output (owned by the decoder).</summary>
    internal AVChannelLayout* ChannelLayout => &_codec->ch_layout;

    /// <summary>Opens <paramref name="path"/> and prepares its best audio stream for decoding.</summary>
    /// <exception cref="UnsupportedAudioException">Unsupported format, DRM protected or corrupt.</exception>
    /// <exception cref="AudioBackendException">FFmpeg could not be loaded.</exception>
    public static TrackDecoder Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        FfmpegLoader.EnsureLoaded();
        EnsureQuietLog();

        bool drm;
        try
        {
            drm = AsfDrmDetector.IsDrmProtected(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnsupportedAudioException(path, UnsupportedAudioReason.Format, $"Cannot read '{path}': {ex.Message}", ex);
        }

        if (drm)
        {
            throw new UnsupportedAudioException(path, UnsupportedAudioReason.Drm, $"'{path}' is protected by Windows Media DRM.");
        }

        AVFormatContext* format = null;
        AVCodecContext* codec = null;
        try
        {
            var r = ffmpeg.avformat_open_input(&format, path, null, null);
            if (r < 0)
            {
                format = null;
                throw Unsupported(path, UnsupportedAudioReason.Format, "is not a supported audio file", r);
            }

            r = ffmpeg.avformat_find_stream_info(format, null);
            if (r < 0)
            {
                throw Unsupported(path, UnsupportedAudioReason.Corrupt, "could not be analysed", r);
            }

            AVCodec* decoder = null;
            var index = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &decoder, 0);
            if (index < 0 || decoder == null)
            {
                throw Unsupported(path, UnsupportedAudioReason.Format,
                    index == ffmpeg.AVERROR_DECODER_NOT_FOUND ? "uses an unsupported codec" : "has no audio stream", index);
            }

            var stream = format->streams[index];
            codec = ffmpeg.avcodec_alloc_context3(decoder);
            ThrowIfNull(codec, path);
            r = ffmpeg.avcodec_parameters_to_context(codec, stream->codecpar);
            if (r < 0)
            {
                throw Unsupported(path, UnsupportedAudioReason.Format, "has invalid codec parameters", r);
            }

            // Gapless (spec §8.2): the decoder needs the packet time base to apply skip samples.
            codec->pkt_timebase = stream->time_base;
            var codecName = ffmpeg.avcodec_get_name(stream->codecpar->codec_id) ?? string.Empty;
            if (!PrimingCodecs.Contains(codecName))
            {
                // Lossless sources must decode perfectly or not at all.
                codec->err_recognition |= ffmpeg.AV_EF_CRCCHECK | ffmpeg.AV_EF_EXPLODE;
            }

            r = ffmpeg.avcodec_open2(codec, decoder, null);
            if (r < 0)
            {
                throw Unsupported(path, UnsupportedAudioReason.Format, "could not open the decoder", r);
            }

            if (codec->sample_rate <= 0 || codec->ch_layout.nb_channels <= 0)
            {
                throw new UnsupportedAudioException(path, UnsupportedAudioReason.Format, $"'{path}' has no valid audio format.");
            }

            var result = new TrackDecoder(path, format, codec, index);
            format = null;
            codec = null;
            return result;
        }
        finally
        {
            if (codec != null)
            {
                ffmpeg.avcodec_free_context(&codec);
            }

            if (format != null)
            {
                ffmpeg.avformat_close_input(&format);
            }
        }
    }

    /// <summary>
    /// Decodes the next frame into <see cref="Frame"/> (valid until the next call).
    /// Returns false at the end of the stream.
    /// </summary>
    /// <exception cref="UnsupportedAudioException">The file is corrupt.</exception>
    internal bool ReadFrame()
    {
        ObjectDisposedException.ThrowIf(_frame == null, this);
        if (_finished)
        {
            return false;
        }

        var again = ffmpeg.AVERROR(ffmpeg.EAGAIN);
        while (true)
        {
            ffmpeg.av_frame_unref(_frame);
            var r = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (r == 0)
            {
                if (_frame->format != (int)Format.SampleFormat
                    || _frame->sample_rate != Format.SampleRate
                    || _frame->ch_layout.nb_channels != Format.Channels)
                {
                    throw new UnsupportedAudioException(SourcePath, UnsupportedAudioReason.Format,
                        $"'{SourcePath}' changes audio format in the middle of the stream.");
                }

                DecodedFrames += _frame->nb_samples;
                DamagedFrames += _pendingDamaged;
                _pendingDamaged = 0;
                return true;
            }

            if (r == ffmpeg.AVERROR_EOF)
            {
                _finished = true;
                CheckDeclaredLength();
                return false;
            }

            if (r != again)
            {
                TolerateOrThrow(r);
                continue;
            }

            Feed(again);
        }
    }

    /// <summary>Sends the next packet of the audio stream (or the flush request at end of file).</summary>
    private void Feed(int again)
    {
        while (true)
        {
            var r = ffmpeg.av_read_frame(_format, _packet);
            if (r == ffmpeg.AVERROR_EOF)
            {
                if (!_flushSent)
                {
                    _flushSent = true;
                    ffmpeg.avcodec_send_packet(_codec, null);
                }

                return;
            }

            if (r < 0)
            {
                throw Unsupported(SourcePath, UnsupportedAudioReason.Corrupt, "could not be read", r);
            }

            try
            {
                if (_packet->stream_index != _streamIndex)
                {
                    continue;
                }

                ulong size;
                if (ffmpeg.av_packet_get_side_data(_packet, AVPacketSideDataType.AV_PKT_DATA_SKIP_SAMPLES, &size) != null)
                {
                    SawSkipSamples = true;
                }

                r = ffmpeg.avcodec_send_packet(_codec, _packet);
                if (r < 0 && r != again)
                {
                    TolerateOrThrow(r);
                }

                return;
            }
            finally
            {
                ffmpeg.av_packet_unref(_packet);
            }
        }
    }

    private void TolerateOrThrow(int error)
    {
        if (_lossy && error == ffmpeg.AVERROR_INVALIDDATA && ++_lossyErrors <= MaxTolerableLossyErrors)
        {
            _pendingDamaged++;
            return;
        }

        throw Unsupported(SourcePath, UnsupportedAudioReason.Corrupt, "is damaged", error);
    }

    private void CheckDeclaredLength()
    {
        if (DeclaredFrames is { } declared && DecodedFrames < declared)
        {
            throw new UnsupportedAudioException(SourcePath, UnsupportedAudioReason.Corrupt,
                $"'{SourcePath}' is truncated: {DecodedFrames} of {declared} samples decoded.");
        }

        if (DecodedFrames == 0)
        {
            throw new UnsupportedAudioException(SourcePath, UnsupportedAudioReason.Corrupt, $"'{SourcePath}' contains no audio.");
        }
    }

    /// <summary>Metadata value from the container or the audio stream (case-insensitive key), or null.</summary>
    public string? GetTag(string key)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        var entry = ffmpeg.av_dict_get(_format->metadata, key, null, 0);
        if (entry == null)
        {
            entry = ffmpeg.av_dict_get(_format->streams[_streamIndex]->metadata, key, null, 0);
        }

        return entry == null ? null : Marshal.PtrToStringUTF8((IntPtr)entry->value);
    }

    public void Dispose()
    {
        if (_frame != null)
        {
            var frame = _frame;
            ffmpeg.av_frame_free(&frame);
            _frame = null;
        }

        if (_packet != null)
        {
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }

        if (_codec != null)
        {
            var codec = _codec;
            ffmpeg.avcodec_free_context(&codec);
            _codec = null;
        }

        if (_format != null)
        {
            var format = _format;
            ffmpeg.avformat_close_input(&format);
            _format = null;
        }
    }

    private static int _logConfigured;

    private static void EnsureQuietLog()
    {
        if (Interlocked.Exchange(ref _logConfigured, 1) == 0)
        {
            // Problems surface as exceptions; keep FFmpeg's console chatter to real errors.
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
        }
    }

    private static void ThrowIfNull(void* p, string path)
    {
        if (p == null)
        {
            throw new OutOfMemoryException($"FFmpeg allocation failed while opening '{path}'.");
        }
    }

    internal static UnsupportedAudioException Unsupported(string path, UnsupportedAudioReason reason, string what, int error) =>
        new(path, reason, $"'{path}' {what} ({ErrorText(error)}).");

    internal static string ErrorText(int error)
    {
        const int size = 256;
        var buffer = stackalloc byte[size];
        return ffmpeg.av_strerror(error, buffer, size) == 0
            ? Marshal.PtrToStringUTF8((IntPtr)buffer) ?? $"error {error}"
            : $"error {error}";
    }
}
