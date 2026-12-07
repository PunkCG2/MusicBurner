using FFmpeg.AutoGen;
using MusicBurner.Audio.Native;
using MusicBurner.Core.Rip;

namespace MusicBurner.Audio.Encoding;

/// <summary>
/// Encodes CD PCM (s16le, stereo interleaved, 44 100 Hz) to a FLAC or MP3 file with FFmpeg
/// (CD rip spec §6.3). The muxer writes no metadata: <c>TagWriter</c> adds tags afterwards.
/// </summary>
/// <remarks>
/// The output is opened with <c>avio_open</c>, so it is seekable: the FLAC muxer rewrites STREAMINFO
/// (length, MD5) and the MP3 muxer rewrites the Xing/LAME header in the trailer.
/// <see cref="Dispose"/> without <see cref="Finish"/> frees every native resource and leaves the
/// incomplete file on disk for the caller to delete.
/// </remarks>
public sealed unsafe class FfmpegEncoder : IAudioEncoder
{
    private const int SampleRate = 44100;
    private const int Channels = 2;
    private const int BytesPerFrame = 4;

    /// <summary>Frame size used if the codec does not fix one.</summary>
    private const int DefaultFrameSize = 4096;

    private readonly string _path;
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private SwrContext* _swr;
    private AVFrame* _frame;
    private AVPacket* _packet;
    private readonly byte[] _pending;
    private readonly int _frameSize;
    private int _pendingBytes;
    private long _pts;
    private bool _finished;

    /// <summary>Creates (overwrites) <paramref name="path"/> and writes the container header.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A quality value of <paramref name="settings"/> is out of range.</exception>
    /// <exception cref="AudioBackendException">FFmpeg is missing or failed (message from <c>av_strerror</c>).</exception>
    public FfmpegEncoder(string path, EncodeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validated();
        FfmpegLoader.EnsureLoaded();
        _path = path;

        try
        {
            Open(settings);
            _frameSize = _codec->frame_size > 0 ? _codec->frame_size : DefaultFrameSize;
            AllocateBuffers();
            _pending = new byte[_frameSize * BytesPerFrame];
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> pcm)
    {
        ThrowIfUnusable();
        if (pcm.Length % BytesPerFrame != 0)
        {
            throw new ArgumentException("PCM must contain whole 16-bit stereo frames (a multiple of 4 bytes).", nameof(pcm));
        }

        while (!pcm.IsEmpty)
        {
            var take = Math.Min(pcm.Length, _pending.Length - _pendingBytes);
            pcm[..take].CopyTo(_pending.AsSpan(_pendingBytes));
            _pendingBytes += take;
            pcm = pcm[take..];

            if (_pendingBytes == _pending.Length)
            {
                EncodePending();
            }
        }
    }

    /// <inheritdoc />
    public void Finish()
    {
        ThrowIfUnusable();

        // Any failure from here on leaves the encoder unusable; Dispose still releases everything.
        _finished = true;
        if (_pendingBytes > 0)
        {
            // Both encoders accept a smaller last frame (AV_CODEC_CAP_SMALL_LAST_FRAME).
            EncodePending();
        }

        Check(ffmpeg.avcodec_send_frame(_codec, null), "flush the encoder for");
        Drain();
        Check(ffmpeg.av_write_trailer(_format), "finish");
        Check(ffmpeg.avio_closep(&_format->pb), "close");
    }

    public void Dispose()
    {
        _finished = true;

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

        if (_swr != null)
        {
            var swr = _swr;
            ffmpeg.swr_free(&swr);
            _swr = null;
        }

        if (_codec != null)
        {
            var codec = _codec;
            ffmpeg.avcodec_free_context(&codec);
            _codec = null;
        }

        if (_format != null)
        {
            if (_format->pb != null)
            {
                ffmpeg.avio_closep(&_format->pb);
            }

            // Also runs the muxer's deinit when the header was written but the trailer was not.
            ffmpeg.avformat_free_context(_format);
            _format = null;
        }
    }

    private void Open(EncodeSettings settings)
    {
        var flac = settings.Format == RipFormat.Flac;
        var muxer = flac ? "flac" : "mp3";
        var encoderName = flac ? "flac" : "libmp3lame";

        AVFormatContext* format = null;
        Check(ffmpeg.avformat_alloc_output_context2(&format, null, muxer, _path), "prepare");
        _format = format;

        // No "encoder" tag or other metadata from the muxer (TagWriter writes the tags).
        _format->flags |= ffmpeg.AVFMT_FLAG_BITEXACT;

        var encoder = ffmpeg.avcodec_find_encoder_by_name(encoderName);
        if (encoder == null)
        {
            throw new AudioBackendException($"The FFmpeg build has no '{encoderName}' encoder (needed for '{_path}').");
        }

        var stream = ffmpeg.avformat_new_stream(_format, null);
        ThrowIfNull(stream);

        _codec = ffmpeg.avcodec_alloc_context3(encoder);
        ThrowIfNull(_codec);
        _codec->sample_rate = SampleRate;
        _codec->sample_fmt = ChooseSampleFormat(encoder);
        _codec->time_base = new AVRational { num = 1, den = SampleRate };
        ffmpeg.av_channel_layout_default(&_codec->ch_layout, Channels);

        if (flac)
        {
            _codec->compression_level = settings.FlacLevel;
        }
        else if (settings.Mp3Mode == Mp3Mode.Vbr)
        {
            _codec->flags |= ffmpeg.AV_CODEC_FLAG_QSCALE;
            _codec->global_quality = settings.Mp3VbrQuality * ffmpeg.FF_QP2LAMBDA;
        }
        else
        {
            _codec->bit_rate = settings.Mp3CbrKbps * 1000L;
        }

        if ((_format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
        {
            _codec->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        }

        Check(ffmpeg.avcodec_open2(_codec, encoder, null), "open the encoder for");
        Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, _codec), "configure");
        stream->time_base = _codec->time_base;

        Check(ffmpeg.avio_open(&_format->pb, _path, ffmpeg.AVIO_FLAG_WRITE), "create");

        AVDictionary* options = null;
        try
        {
            if (!flac)
            {
                // No ID3v2 tag from the muxer; the Xing/LAME header (write_xing, default on) stays.
                ffmpeg.av_dict_set(&options, "id3v2_version", "0", 0);
            }

            Check(ffmpeg.avformat_write_header(_format, &options), "write the header of");
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    private void AllocateBuffers()
    {
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
        ThrowIfNull(_packet);
        ThrowIfNull(_frame);

        _frame->format = (int)_codec->sample_fmt;
        _frame->sample_rate = SampleRate;
        _frame->nb_samples = _frameSize;
        Check(ffmpeg.av_channel_layout_copy(&_frame->ch_layout, &_codec->ch_layout), "prepare");
        Check(ffmpeg.av_frame_get_buffer(_frame, 0), "allocate buffers for");

        AVChannelLayout input;
        ffmpeg.av_channel_layout_default(&input, Channels);
        SwrContext* swr = null;
        int r;
        try
        {
            r = ffmpeg.swr_alloc_set_opts2(&swr,
                &_codec->ch_layout, _codec->sample_fmt, SampleRate,
                &input, AVSampleFormat.AV_SAMPLE_FMT_S16, SampleRate,
                0, null);
        }
        finally
        {
            ffmpeg.av_channel_layout_uninit(&input);
        }

        _swr = swr;
        Check(r, "prepare the sample converter for");
        Check(ffmpeg.swr_init(_swr), "prepare the sample converter for");
    }

    /// <summary>Encodes the buffered PCM (one full codec frame, or the shorter last one).</summary>
    private void EncodePending()
    {
        var frames = _pendingBytes / BytesPerFrame;
        Check(ffmpeg.av_frame_make_writable(_frame), "encode");
        _frame->nb_samples = frames;

        fixed (byte* src = _pending)
        {
            var input = src;
            var converted = ffmpeg.swr_convert(_swr, (byte**)&_frame->data, frames, &input, frames);
            Check(converted, "convert samples for");
            if (converted != frames)
            {
                throw new AudioBackendException($"FFmpeg converted {converted} of {frames} samples for '{_path}'.");
            }
        }

        _frame->pts = _pts;
        _pts += frames;
        _pendingBytes = 0;

        Check(ffmpeg.avcodec_send_frame(_codec, _frame), "encode");
        Drain();
    }

    /// <summary>Writes every packet the encoder has ready.</summary>
    private void Drain()
    {
        var again = ffmpeg.AVERROR(ffmpeg.EAGAIN);
        var stream = _format->streams[0];
        while (true)
        {
            var r = ffmpeg.avcodec_receive_packet(_codec, _packet);
            if (r == again || r == ffmpeg.AVERROR_EOF)
            {
                return;
            }

            Check(r, "encode");
            ffmpeg.av_packet_rescale_ts(_packet, _codec->time_base, stream->time_base);
            _packet->stream_index = stream->index;

            // Takes ownership of the packet's data and leaves it blank.
            Check(ffmpeg.av_interleaved_write_frame(_format, _packet), "write");
        }
    }

    /// <summary>Plain 16-bit if the encoder accepts it (FLAC), else planar 16-bit, else its first format.</summary>
    private static AVSampleFormat ChooseSampleFormat(AVCodec* encoder)
    {
        AVSampleFormat* formats = null;
        var count = 0;
        var r = ffmpeg.avcodec_get_supported_config(null, encoder, AVCodecConfig.AV_CODEC_CONFIG_SAMPLE_FORMAT, 0,
            (void**)&formats, &count);
        if (r < 0 || formats == null || count == 0)
        {
            return AVSampleFormat.AV_SAMPLE_FMT_S16;
        }

        var supported = new ReadOnlySpan<AVSampleFormat>(formats, count);
        if (supported.Contains(AVSampleFormat.AV_SAMPLE_FMT_S16))
        {
            return AVSampleFormat.AV_SAMPLE_FMT_S16;
        }

        return supported.Contains(AVSampleFormat.AV_SAMPLE_FMT_S16P) ? AVSampleFormat.AV_SAMPLE_FMT_S16P : supported[0];
    }

    private void ThrowIfUnusable()
    {
        ObjectDisposedException.ThrowIf(_codec == null, this);
        if (_finished)
        {
            throw new InvalidOperationException($"The encoder for '{_path}' is already finished.");
        }
    }

    private void Check(int result, string what)
    {
        if (result < 0)
        {
            throw new AudioBackendException($"FFmpeg could not {what} '{_path}': {TrackDecoder.ErrorText(result)}.");
        }
    }

    private void ThrowIfNull(void* p)
    {
        if (p == null)
        {
            throw new OutOfMemoryException($"FFmpeg allocation failed while encoding '{_path}'.");
        }
    }
}
