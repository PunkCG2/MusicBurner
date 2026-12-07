using FFmpeg.AutoGen;
using MusicBurner.Audio.Native;

namespace MusicBurner.Audio.Tests;

/// <summary>
/// Only win-x64 binaries are shipped in v1; on other platforms these tests are skipped.
/// </summary>
public class FfmpegLoaderTests
{
    [SkippableFact]
    public void EnsureLoaded_ReturnsVersion()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

        var version = FfmpegLoader.EnsureLoaded();

        version.Should().StartWith("9.0.");
    }

    [SkippableFact]
    public void EnsureLoaded_IsIdempotent()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

        var first = FfmpegLoader.EnsureLoaded();
        var second = FfmpegLoader.EnsureLoaded();

        second.Should().BeSameAs(first);
    }

    [SkippableFact]
    public void EnsureLoaded_BuildIsMinimalLgpl()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

        FfmpegLoader.EnsureLoaded();

        ffmpeg.avutil_license().Should().Be("LGPL version 2.1 or later");
        ffmpeg.avcodec_license().Should().Be("LGPL version 2.1 or later");
        ffmpeg.avformat_license().Should().Be("LGPL version 2.1 or later");
        ffmpeg.swresample_license().Should().Be("LGPL version 2.1 or later");

        var configuration = ffmpeg.avcodec_configuration();
        configuration.Should().NotContain("--enable-gpl").And.NotContain("--enable-nonfree");
        configuration.Should().Contain("--disable-avfilter");
        configuration.Should().Contain("--enable-decoder='mp3float,mp3,flac,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,wmav1,wmav2,wmapro,wmalossless'");
        configuration.Should().Contain("--enable-decoder='pcm_u8,pcm_s16be,pcm_s24be,pcm_f64le,pcm_alaw,pcm_mulaw'");
        configuration.Should().Contain("--enable-demuxer='mp3,flac,wav,asf'");
        configuration.Should().Contain("--enable-libmp3lame");
        configuration.Should().Contain("--enable-encoder='flac,libmp3lame'");
        configuration.Should().Contain("--enable-muxer='flac,mp3'");
    }

    [SkippableFact]
    public unsafe void EnsureLoaded_HasRipEncoders()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

        FfmpegLoader.EnsureLoaded();

        ((nint)ffmpeg.avcodec_find_encoder_by_name("flac")).Should().NotBe(0);
        ((nint)ffmpeg.avcodec_find_encoder_by_name("libmp3lame")).Should().NotBe(0);
        ((nint)ffmpeg.av_guess_format("flac", null, null)).Should().NotBe(0);
        ((nint)ffmpeg.av_guess_format("mp3", null, null)).Should().NotBe(0);
    }
}
