using FFmpeg.AutoGen;

namespace MusicBurner.Audio;

/// <summary>
/// libswresample wrapper: any decoder format to interleaved stereo float at 44.1 kHz
/// (spec §8.4–8.5). High quality settings: <c>filter_size=64</c>, <c>phase_shift=10</c>.
/// Mono is converted as mono and then duplicated to both channels (swresample's own
/// mono-to-stereo matrix would attenuate it by 3 dB); more than two channels are downmixed
/// by swresample. One instance keeps its filter state across every frame it converts, so
/// consecutive tracks fed to the same instance have no discontinuity at the boundary.
/// </summary>
internal sealed unsafe class FloatConverter : IDisposable
{
    private const int FilterSize = 64;
    private const int PhaseShift = 10;

    private SwrContext* _swr;
    private readonly int _outChannels;
    private float[] _raw = new float[8192];
    private float[] _stereo = new float[8192];
    private int _count;

    public FloatConverter(TrackDecoder decoder)
    {
        CurrentPath = decoder.SourcePath;
        var format = decoder.Format;
        _outChannels = format.Channels == 1 ? 1 : 2;

        AVChannelLayout inLayout;
        AVChannelLayout outLayout;
        var source = decoder.ChannelLayout;
        if (source->order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
        {
            ffmpeg.av_channel_layout_default(&inLayout, format.Channels);
        }
        else
        {
            inLayout = default;
            Check(ffmpeg.av_channel_layout_copy(&inLayout, source), decoder.SourcePath);
        }

        ffmpeg.av_channel_layout_default(&outLayout, _outChannels);
        try
        {
            SwrContext* swr = null;
            Check(ffmpeg.swr_alloc_set_opts2(&swr,
                &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, AudioProbe.CdSampleRate,
                &inLayout, format.SampleFormat, format.SampleRate,
                0, null), decoder.SourcePath);
            _swr = swr;
            Check(ffmpeg.av_opt_set_int(swr, "filter_size", FilterSize, 0), decoder.SourcePath);
            Check(ffmpeg.av_opt_set_int(swr, "phase_shift", PhaseShift, 0), decoder.SourcePath);

            // swresample would pick s16 internally for s16 input, resampling in integer arithmetic.
            // Force float (double only for double sources) so every path resamples in float.
            var internalFormat = format.SampleFormat is AVSampleFormat.AV_SAMPLE_FMT_DBL or AVSampleFormat.AV_SAMPLE_FMT_DBLP
                ? AVSampleFormat.AV_SAMPLE_FMT_DBLP
                : AVSampleFormat.AV_SAMPLE_FMT_FLTP;
            Check(ffmpeg.av_opt_set_sample_fmt(swr, "internal_sample_fmt", internalFormat, 0), decoder.SourcePath);
            Check(ffmpeg.swr_init(swr), decoder.SourcePath);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            ffmpeg.av_channel_layout_uninit(&inLayout);
            ffmpeg.av_channel_layout_uninit(&outLayout);
        }
    }

    /// <summary>Source file being converted, named in error messages (a converter can span several tracks).</summary>
    public string CurrentPath { get; set; }

    /// <summary>Interleaved stereo output of the last <see cref="Convert"/> or <see cref="Flush"/> call.</summary>
    public ReadOnlySpan<float> Output => (_outChannels == 1 ? _stereo : _raw).AsSpan(0, _count * 2);

    /// <summary>Converts one decoded frame; returns the number of output frames in <see cref="Output"/>.</summary>
    public int Convert(AVFrame* frame) => Run(frame->extended_data, frame->nb_samples);

    /// <summary>Drains the resampler's delay line; call until it returns 0.</summary>
    public int Flush() => Run(null, 0);

    private int Run(byte** input, int inputFrames)
    {
        var capacity = Math.Max(ffmpeg.swr_get_out_samples(_swr, inputFrames), 0) + 32;
        if (_raw.Length < capacity * _outChannels)
        {
            _raw = new float[capacity * _outChannels];
        }

        int produced;
        fixed (float* p = _raw)
        {
            var outPtr = (byte*)p;
            produced = ffmpeg.swr_convert(_swr, &outPtr, capacity, input, inputFrames);
        }

        if (produced < 0)
        {
            throw TrackDecoder.Unsupported(CurrentPath, UnsupportedAudioReason.Format, "could not be resampled", produced);
        }

        if (_outChannels == 1)
        {
            if (_stereo.Length < produced * 2)
            {
                _stereo = new float[produced * 2];
            }

            for (var i = 0; i < produced; i++)
            {
                _stereo[2 * i] = _stereo[2 * i + 1] = _raw[i];
            }
        }

        _count = produced;
        return produced;
    }

    public void Dispose()
    {
        if (_swr != null)
        {
            var swr = _swr;
            ffmpeg.swr_free(&swr);
            _swr = null;
        }
    }

    private static void Check(int result, string path)
    {
        if (result < 0)
        {
            throw TrackDecoder.Unsupported(path, UnsupportedAudioReason.Format, "cannot be converted by the resampler", result);
        }
    }
}
