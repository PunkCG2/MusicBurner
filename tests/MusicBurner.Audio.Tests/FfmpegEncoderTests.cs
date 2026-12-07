using MusicBurner.Audio.Encoding;
using MusicBurner.Core.Rip;

namespace MusicBurner.Audio.Tests;

/// <summary>Only win-x64 FFmpeg binaries are shipped in v1; on other platforms these tests are skipped.</summary>
public sealed class FfmpegEncoderTests : IDisposable
{
    private const int SampleRate = 44100;
    private const int Frames = 3 * SampleRate; // 132 300
    private const int BytesPerFrame = 4; // s16le stereo

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mb-encoder-" + Guid.NewGuid().ToString("N"));

    public FfmpegEncoderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [SkippableTheory]
    [InlineData(8)]
    [InlineData(0)]
    public unsafe void Flac_roundtrip_is_bit_exact(int level)
    {
        SkipUnlessWindows();
        var pcm = RandomPcm();
        var path = Path.Combine(_dir, $"level{level}.flac");

        Encode(path, new EncodeSettings(RipFormat.Flac, FlacLevel: level), pcm);

        using var decoder = TrackDecoder.Open(path);
        decoder.Codec.Should().Be("flac");
        decoder.SampleRate.Should().Be(SampleRate);
        decoder.Channels.Should().Be(2);
        decoder.BitsPerSample.Should().Be(16);

        using var decoded = new MemoryStream();
        while (decoder.ReadFrame())
        {
            var frame = decoder.Frame;
            frame->format.Should().Be((int)FFmpeg.AutoGen.AVSampleFormat.AV_SAMPLE_FMT_S16);
            decoded.Write(new ReadOnlySpan<byte>(frame->data[0], frame->nb_samples * BytesPerFrame));
        }

        decoder.DecodedFrames.Should().Be(Frames);
        decoded.ToArray().AsSpan().SequenceEqual(pcm).Should().BeTrue("FLAC is lossless");
    }

    [SkippableFact]
    public void Mp3_vbr_and_cbr_open_with_expected_duration()
    {
        SkipUnlessWindows();
        var pcm = RandomPcm();
        var vbr = Path.Combine(_dir, "v0.mp3");
        var cbr = Path.Combine(_dir, "cbr128.mp3");

        Encode(vbr, new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 0), pcm);
        Encode(cbr, new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Cbr, Mp3CbrKbps: 128), pcm);

        DecodedLength(vbr).Should().BeInRange(Frames - 1152, Frames + 1152);
        DecodedLength(cbr).Should().BeInRange(Frames - 1152, Frames + 1152);
        new FileInfo(cbr).Length.Should().BeInRange(48_000 - 2_000, 48_000 + 2_000);
    }

    [SkippableFact]
    public void Mp3_quality_settings_reach_lame()
    {
        SkipUnlessWindows();
        var pcm = RandomPcm();
        long Size(string name, EncodeSettings settings)
        {
            var path = Path.Combine(_dir, name);
            Encode(path, settings, pcm);
            return new FileInfo(path).Length;
        }

        var v0 = Size("v0.mp3", new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 0));
        var v9 = Size("v9.mp3", new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 9));
        var cbr320 = Size("320.mp3", new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Cbr, Mp3CbrKbps: 320));

        v9.Should().BeLessThan(v0);
        cbr320.Should().BeInRange(120_000 - 4_000, 120_000 + 4_000);
    }

    [SkippableFact]
    public void Mp3_has_xing_header()
    {
        SkipUnlessWindows();
        var path = Path.Combine(_dir, "xing.mp3");

        Encode(path, new EncodeSettings(RipFormat.Mp3), RandomPcm());

        var head = File.ReadAllBytes(path).AsSpan(0, 4096);
        head.StartsWith("ID3"u8).Should().BeFalse("the muxer writes no metadata; TagWriter adds tags later");

        var tag = head.IndexOf("Xing"u8);
        if (tag < 0)
        {
            tag = head.IndexOf("Info"u8);
        }

        tag.Should().BeGreaterThanOrEqualTo(0, "the mp3 muxer writes a Xing/Info header");

        // Xing layout: tag, 4-byte big-endian flags, then (flags bit 0) a 4-byte big-endian frame count.
        var flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[(tag + 4)..]);
        (flags & 1).Should().Be(1u, "the frame count field must be present");
        var frameCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[(tag + 8)..]);

        // 3 s = 132 300 samples, about 115 frames of 1152: proves the trailer rewrote the placeholder.
        frameCount.Should().BeGreaterThan(100);
    }

    [SkippableTheory]
    [InlineData(".flac")]
    [InlineData(".mp3")]
    public void Non_ascii_paths_are_written_exactly(string extension)
    {
        SkipUnlessWindows();
        var folder = Path.Combine(_dir, "Ñandú – Café 日本");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "Canción ñ — 日本" + extension);
        var settings = new EncodeSettings(extension == ".flac" ? RipFormat.Flac : RipFormat.Mp3);

        Encode(path, settings, RandomPcm());

        Directory.GetFiles(folder).Should().ContainSingle().Which.Should().Be(path);
        DecodedLength(path).Should().BeInRange(Frames - 1152, Frames + 1152);
    }

    [SkippableFact]
    public void Writes_in_odd_chunk_sizes()
    {
        SkipUnlessWindows();
        var pcm = RandomPcm();
        var path = Path.Combine(_dir, "chunks.flac");

        using (var encoder = new FfmpegEncoderFactory().Create(path, new EncodeSettings(RipFormat.Flac)))
        {
            // Chunks that do not align with the codec frame size (multiples of 4 bytes = whole frames).
            var offset = 0;
            var sizes = new[] { 4, 2352 * 4, 588 * 4 * 7, 12 };
            for (var i = 0; offset < pcm.Length; i++)
            {
                var size = Math.Min(sizes[i % sizes.Length], pcm.Length - offset);
                encoder.Write(pcm.AsSpan(offset, size));
                offset += size;
            }

            encoder.Finish();
        }

        DecodedLength(path).Should().Be(Frames);
    }

    [SkippableFact]
    public void Dispose_without_finish_leaves_partial_file_that_can_be_deleted()
    {
        SkipUnlessWindows();
        var path = Path.Combine(_dir, "partial.mp3");

        var encoder = new FfmpegEncoderFactory().Create(path, new EncodeSettings(RipFormat.Mp3));
        encoder.Write(RandomPcm().AsSpan(0, SampleRate * BytesPerFrame));
        encoder.Dispose();
        encoder.Dispose();

        File.Exists(path).Should().BeTrue();
        File.Delete(path); // the native handle was released
        File.Exists(path).Should().BeFalse();
    }

    [SkippableFact]
    public void Write_after_finish_throws()
    {
        SkipUnlessWindows();
        var path = Path.Combine(_dir, "done.flac");
        using var encoder = new FfmpegEncoderFactory().Create(path, new EncodeSettings(RipFormat.Flac));
        encoder.Write(RandomPcm().AsSpan(0, 4096));
        encoder.Finish();

        var write = () => encoder.Write(new byte[4]);
        write.Should().Throw<InvalidOperationException>();
    }

    [SkippableFact]
    public void Rejects_partial_sample_frames_and_invalid_settings()
    {
        SkipUnlessWindows();
        var factory = new FfmpegEncoderFactory();

        var invalid = () => factory.Create(Path.Combine(_dir, "bad.flac"), new EncodeSettings(RipFormat.Flac, FlacLevel: 9));
        invalid.Should().Throw<ArgumentOutOfRangeException>();

        using var encoder = factory.Create(Path.Combine(_dir, "odd.flac"), new EncodeSettings(RipFormat.Flac));
        var odd = () => encoder.Write(new byte[6]);
        odd.Should().Throw<ArgumentException>();
    }

    [SkippableFact]
    public void Unwritable_path_throws_audio_backend_exception()
    {
        SkipUnlessWindows();
        var path = Path.Combine(_dir, "missing-folder", "x.flac");

        var create = () => new FfmpegEncoderFactory().Create(path, new EncodeSettings(RipFormat.Flac));

        create.Should().Throw<MusicBurner.Audio.Native.AudioBackendException>().WithMessage("*x.flac*");
    }

    private static void SkipUnlessWindows() =>
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

    private static void Encode(string path, EncodeSettings settings, byte[] pcm)
    {
        using var encoder = new FfmpegEncoderFactory().Create(path, settings);
        // CD-sized reads: 2352 bytes = 588 frames per sector, 27 sectors per chunk.
        const int chunk = 2352 * 27;
        for (var offset = 0; offset < pcm.Length; offset += chunk)
        {
            encoder.Write(pcm.AsSpan(offset, Math.Min(chunk, pcm.Length - offset)));
        }

        encoder.Finish();
    }

    private static long DecodedLength(string path)
    {
        using var decoder = TrackDecoder.Open(path);
        while (decoder.ReadFrame())
        {
        }

        return decoder.DecodedFrames;
    }

    /// <summary>3 s of seeded noise at about -6 dBFS (full-scale noise is fine for FLAC but not musical).</summary>
    private static byte[] RandomPcm()
    {
        var random = new Random(20261207);
        var pcm = new byte[Frames * BytesPerFrame];
        for (var i = 0; i < pcm.Length; i += 2)
        {
            var sample = (short)random.Next(-16384, 16384);
            pcm[i] = (byte)sample;
            pcm[i + 1] = (byte)(sample >> 8);
        }

        return pcm;
    }
}
