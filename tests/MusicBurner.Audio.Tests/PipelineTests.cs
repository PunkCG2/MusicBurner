using System.Buffers.Binary;
using System.Security.Cryptography;
using MusicBurner.Audio.Loudness;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;

namespace MusicBurner.Audio.Tests;

/// <summary>
/// Decode pipeline and PCM image (spec §8). Tests that decode need the win-x64 FFmpeg build and
/// are skipped elsewhere; tests that use encoded fixtures are skipped if fixtures/make.sh has not
/// been run. WAV inputs are generated in code where possible.
/// </summary>
public sealed class PipelineTests : IDisposable
{
    private const int Fps = DiscLayoutBuilder.FramesPerSector;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "mb-audio-tests-" + Guid.NewGuid().ToString("N"));

    public PipelineTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ------------------------------------------------------------------ Probe

    [SkippableFact]
    public void Probe_Mp3WithLame_FramesExactlyMatchOriginal()
    {
        var info = AudioProbe.Probe(Fixture("mp3_lame.mp3"));

        info.Frames44k.Should().Be(88200);
        info.HasGaplessInfo.Should().BeTrue();
        info.Codec.Should().Be("mp3");
        info.SampleRate.Should().Be(44100);
        info.Channels.Should().Be(2);
    }

    [SkippableFact]
    public void Probe_Mp3NoLame_AcceptedHasGaplessFalse()
    {
        var info = AudioProbe.Probe(Fixture("mp3_nolame.mp3"));

        info.HasGaplessInfo.Should().BeFalse();
        info.Frames44k.Should().BeGreaterThanOrEqualTo(88200, "without gapless info the encoder delay/padding stay in");
    }

    [SkippableFact]
    public void Probe_Flac24_96k_ReportsSourceFormatAnd44kLength()
    {
        var info = AudioProbe.Probe(Fixture("flac24_96k.flac"));

        info.Should().Be(new AudioInfo(88200, 96000, 24, 2, "flac", true));
    }

    [SkippableFact]
    public void Probe_MonoWav()
    {
        var info = AudioProbe.Probe(Fixture("wav16_44k_mono.wav"));

        info.Should().Be(new AudioInfo(88200, 44100, 16, 1, "pcm_s16le", true));
    }

    [SkippableFact]
    public void Probe_Wma_AcceptedWithoutGaplessInfo()
    {
        var info = AudioProbe.Probe(Fixture("wma.wma"));

        info.Codec.Should().Be("wmav2");
        info.HasGaplessInfo.Should().BeFalse();
        info.Frames44k.Should().BeInRange(80000, 100000);
    }

    [SkippableFact]
    public void Open_DrmWma_ThrowsUnsupportedAudioException()
    {
        RequireFfmpeg();
        var path = Path.Combine(_temp, "drm.wma");
        File.WriteAllBytes(path, SyntheticAsfHeader(AsfDrmDetector.ContentEncryptionObject));

        var act = () => AudioProbe.Probe(path);

        act.Should().Throw<UnsupportedAudioException>().Which.Reason.Should().Be(UnsupportedAudioReason.Drm);
    }

    [SkippableFact]
    public void Open_TruncatedFlac_ThrowsUnsupportedAudioException()
    {
        var bytes = File.ReadAllBytes(Fixture("flac16_44k.flac"));
        var path = Path.Combine(_temp, "truncated.flac");
        File.WriteAllBytes(path, bytes[..(bytes.Length * 6 / 10)]);

        var act = () => AudioProbe.Probe(path);

        act.Should().Throw<UnsupportedAudioException>().Which.Reason.Should().Be(UnsupportedAudioReason.Corrupt);
    }

    [SkippableFact]
    public void Open_NotAudio_ThrowsUnsupportedAudioException()
    {
        RequireFfmpeg();
        var path = Path.Combine(_temp, "notes.mp3");
        File.WriteAllText(path, "this is not audio at all");

        var act = () => AudioProbe.Probe(path);

        act.Should().Throw<UnsupportedAudioException>();
    }

    // ------------------------------------------------------------------ DRM detector (no FFmpeg)

    [Fact]
    public void DrmDetector_ContentEncryptionObject_Detected() =>
        AsfDrmDetector.IsDrmProtected(SyntheticAsfHeader(AsfDrmDetector.ContentEncryptionObject)).Should().BeTrue();

    [Fact]
    public void DrmDetector_ExtendedContentEncryptionObject_Detected() =>
        AsfDrmDetector.IsDrmProtected(SyntheticAsfHeader(AsfDrmDetector.ExtendedContentEncryptionObject)).Should().BeTrue();

    [Fact]
    public void DrmDetector_PlainAsfHeader_NotDetected() =>
        AsfDrmDetector.IsDrmProtected(SyntheticAsfHeader(null)).Should().BeFalse();

    [Fact]
    public void DrmDetector_NonAsfAndTruncated_NotDetected()
    {
        AsfDrmDetector.IsDrmProtected("fLaC\0\0\0\0"u8).Should().BeFalse();
        AsfDrmDetector.IsDrmProtected(SyntheticAsfHeader(AsfDrmDetector.ContentEncryptionObject).AsSpan(0, 40)).Should().BeFalse();
    }

    [SkippableFact]
    public void DrmDetector_RealWmaFixture_NotDetected() =>
        AsfDrmDetector.IsDrmProtected(Fixture("wma.wma")).Should().BeFalse();

    // ------------------------------------------------------------------ Build

    [SkippableFact]
    public void Build_Flac16_44k_BitExactPassthrough()
    {
        var flac = Fixture("flac16_44k.flac");
        var reference = WavData(Fixture("sine_noise_44k16.wav"));
        var p = Project(flac);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        var offset = (int)l.Tracks[0].AudioFrameOffset * 4;
        bytes.AsSpan(offset, reference.Length).SequenceEqual(reference).Should().BeTrue("16/44.1 stereo is copied untouched");
        bytes.AsSpan(offset + reference.Length).IndexOfAnyExcept((byte)0).Should().Be(-1, "the sector padding is silence");
    }

    [SkippableFact]
    public void Build_Flac24_96k_Resampled_DeterministicWithSeed()
    {
        var flac = Fixture("flac24_96k.flac");

        var a = HashOf(Project(flac, seed: 1));
        var b = HashOf(Project(flac, seed: 1));
        var c = HashOf(Project(flac, seed: 2));

        b.Should().Equal(a);
        c.Should().NotEqual(a);
    }

    [SkippableFact]
    public void Build_Flac24_96k_Resampled_KeepsTheSignal()
    {
        var p = Project(Fixture("flac24_96k.flac"));
        var l = DiscLayoutBuilder.Build(p);
        using var image = Build(p, l);
        var bytes = ReadAll(image);

        var meter = new R128Meter(44100);
        meter.Add(ToFloat(bytes.AsSpan((int)l.Tracks[0].AudioFrameOffset * 4, 88200 * 4)));

        // 0.5 sine + 0.05 noise: peak just above 0.5.
        meter.SamplePeak.Should().BeInRange(0.5, 0.6);
    }

    [SkippableFact]
    public void Build_MonoWav_DuplicatedToBothChannels()
    {
        RequireFfmpeg();
        var samples = Enumerable.Range(0, 44100).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / 44100.0) + (i % 7))).ToArray();
        var wav = WriteWav("mono.wav", 1, samples);
        var p = Project(wav);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        var offset = (int)l.Tracks[0].AudioFrameOffset * 4;
        for (var i = 0; i < samples.Length; i++)
        {
            var left = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset + 4 * i));
            var right = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset + 4 * i + 2));
            if (left != samples[i] || right != samples[i])
            {
                Assert.Fail($"Frame {i}: expected {samples[i]}/{samples[i]}, got {left}/{right}.");
            }
        }
    }

    [SkippableFact]
    public void Build_LayoutSilence_PregapAndInitialSilenceAreZero()
    {
        RequireFfmpeg();
        var samples = Enumerable.Repeat((short)1234, 2 * 44100).ToArray();
        var p = Project(WriteWav("loud.wav", 2, samples));
        p.InitialSilenceSectors.Should().Be(225);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        image.TotalFrames.Should().Be((l.LeadOutLba + 150) * Fps);
        const int silentFrames = (150 + 225) * Fps;
        bytes.AsSpan(0, silentFrames * 4).IndexOfAnyExcept((byte)0).Should().Be(-1);
        BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(silentFrames * 4)).Should().Be(1234);
    }

    [SkippableFact]
    public void Build_PauseBetweenTracks_IsSilence()
    {
        RequireFfmpeg();
        var a = WriteWav("a.wav", 2, Enumerable.Repeat((short)500, 2 * 44100).ToArray());
        var b = WriteWav("b.wav", 2, Enumerable.Repeat((short)-700, 2 * 44100).ToArray());
        var p = Project(a, b);
        p.Tracks[1].PauseBeforeSectors = 150;
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        var endOfA = (int)(l.Tracks[0].AudioFrameOffset + p.Tracks[0].SourceFrames);
        var startOfB = (int)l.Tracks[1].AudioFrameOffset;
        startOfB.Should().Be((int)(l.Tracks[1].Index1Lba + 150) * Fps);
        bytes.AsSpan(endOfA * 4, (startOfB - endOfA) * 4).IndexOfAnyExcept((byte)0).Should().Be(-1);
        BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((endOfA - 1) * 4)).Should().Be(500);
        BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(startOfB * 4)).Should().Be(-700);
    }

    [SkippableFact]
    public void Build_ContiguousTracks_NoResetAtBoundary()
    {
        var p = Project(Fixture("sine96k_part1.flac"), Fixture("sine96k_part2.flac"));
        p.Tracks.Select(t => t.SourceFrames).Should().Equal(88200, 88200);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        // Largest step of a 0.5 full-scale 1 kHz sine at 44.1 kHz, plus dither/rounding headroom.
        var maxStep = 2 * 0.5 * 32768 * Math.Sin(Math.PI * 1000 / 44100.0);
        var threshold = maxStep + 4;

        var start = (int)l.Tracks[0].AudioFrameOffset;
        var boundary = start + 88200;
        var worst = 0;
        var worstAt = 0;
        for (var n = start + 200; n < start + 2 * 88200 - 200; n++)
        {
            for (var ch = 0; ch < 2; ch++)
            {
                var s1 = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(n * 4 + 2 * ch));
                var s0 = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((n - 1) * 4 + 2 * ch));
                var step = Math.Abs(s1 - s0);
                if (step > worst)
                {
                    worst = step;
                    worstAt = n;
                }
            }
        }

        worst.Should().BeLessThan((int)Math.Ceiling(threshold),
            $"no click anywhere, including the track boundary at frame {boundary} (worst at {worstAt})");
    }

    [SkippableFact]
    public void Build_MixedFormats_GroupedByFormat_FromParallelHeaderReads()
    {
        // Without ReplayGain the formats come from header reads done in parallel: the 16/44.1 tracks must stay bit
        // exact, and the grouping must not join them with the 24/96 track between them.
        var reference = WavData(Fixture("sine_noise_44k16.wav"));
        var p = Project(Fixture("flac16_44k.flac"), Fixture("flac24_96k.flac"), Fixture("flac16_44k.flac"));
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        foreach (var i in new[] { 0, 2 })
        {
            var offset = (int)l.Tracks[i].AudioFrameOffset * 4;
            bytes.AsSpan(offset, reference.Length).SequenceEqual(reference).Should().BeTrue($"track {i + 1} is copied untouched");
        }
    }

    [SkippableFact]
    public void Build_SourceGoneBeforeTheBurn_ThrowsTheFirstFailingTrack_AndLeavesNoImage()
    {
        var copy = Path.Combine(_temp, "gone.flac");
        File.Copy(Fixture("flac16_44k.flac"), copy);
        var p = Project(Fixture("flac16_44k.flac"), copy, Fixture("flac24_96k.flac"));
        var l = DiscLayoutBuilder.Build(p);
        File.Delete(copy);

        var act = () => Build(p, l);

        act.Should().Throw<UnsupportedAudioException>().Which.Message.Should().Contain("gone.flac");
        Directory.EnumerateFiles(_temp, "*" + PcmImageBuilder.ImageExtension).Should().BeEmpty();
    }

    [SkippableFact]
    public void Build_ReplayGainAlbum_NormalizesDiscToTarget()
    {
        RequireFfmpeg();
        var a = WriteWav("a.wav", 2, Sine(0.25, 5));
        var b = WriteWav("b.wav", 2, Sine(0.5, 5));
        var p = Project(a, b);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l, ReplayGainMode.Album);
        var bytes = ReadAll(image);

        var meters = l.Tracks.Select((t, i) =>
        {
            var m = new R128Meter(44100);
            m.Add(ToFloat(bytes.AsSpan((int)t.AudioFrameOffset * 4, (int)p.Tracks[i].SourceFrames * 4)));
            return m;
        }).ToList();
        R128Meter.AlbumLufs(meters).Should().BeApproximately(ReplayGainCalculator.TargetLufs, 0.2);
        (meters[1].IntegratedLufs() - meters[0].IntegratedLufs()).Should().BeApproximately(6.02, 0.1,
            "album gain keeps the relative level of the tracks");
    }

    [SkippableFact]
    public void Build_ReplayGainTrack_ClampedByMeasuredPeak()
    {
        RequireFfmpeg();
        var samples = Sine(0.05, 5);
        samples[2 * 44100] = samples[2 * 44100 + 1] = (short)(0.9 * 32768); // One loud spike.
        var p = Project(WriteWav("spike.wav", 2, samples));
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l, ReplayGainMode.Track);
        var bytes = ReadAll(image);

        // Loudness alone asks for about +8.7 dB; the 0.9 peak limits the gain to +0.9 dB.
        var offset = (int)l.Tracks[0].AudioFrameOffset * 4;
        var sinePeak = Enumerable.Range(1000, 10000)
            .Max(i => Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset + 4 * i))));
        sinePeak.Should().BeInRange(1790, 1860);
        var spike = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset + 4 * 44100));
        Math.Abs((int)spike).Should().BeGreaterThan(32000);
    }

    [SkippableFact]
    public void Build_Cancelled_DeletesPartialImage()
    {
        RequireFfmpeg();
        var p = Project(WriteWav("x.wav", 2, Sine(0.5, 5)));
        var l = DiscLayoutBuilder.Build(p);
        var dir = Path.Combine(_temp, "img");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => PcmImageBuilder.Build(p, l, new PipelineOptions(), dir, null, cts.Token);

        act.Should().Throw<OperationCanceledException>();
        Directory.GetFiles(dir, "*.mbimg").Should().BeEmpty();
    }

    [SkippableFact]
    public void FilePcmImage_ReadSemanticsAndDisposeDeletesFile()
    {
        RequireFfmpeg();
        var p = Project(WriteWav("x.wav", 2, Sine(0.5, 5)));
        var l = DiscLayoutBuilder.Build(p);
        var image = Build(p, l);
        var path = image.FilePath;

        Path.GetExtension(path).Should().Be(".mbimg");
        File.Exists(path).Should().BeTrue();
        new FileInfo(path).Length.Should().Be(PcmImageBuilder.RequiredBytes(l));
        PcmImageBuilder.RequiredBytes(l).Should().Be(image.TotalFrames * 4);

        var buffer = new byte[4 * 10];
        image.Read(image.TotalFrames - 3, buffer).Should().Be(12);
        image.Read(image.TotalFrames, buffer).Should().Be(0);
        var odd = () => image.Read(0, new byte[6]);
        odd.Should().Throw<ArgumentException>();

        image.Dispose();
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void RequiredBytes_IsWholeProgramAreaPlusPregap()
    {
        var l = new DiscLayout([new TrackLayout(1, -150, 0, 1000, 375 * Fps, null)], 1000, null);

        PcmImageBuilder.RequiredBytes(l).Should().Be(1150L * 588 * 4);
    }

    [SkippableFact]
    public void Build_S16_48k_ResampledToFullLength()
    {
        RequireFfmpeg();
        const int frames = 2 * 48000;
        var samples = new short[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            samples[2 * i] = samples[2 * i + 1] = (short)Math.Round(0.5 * 32767 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0));
        }

        var p = Project(WriteWav("s16_48k.wav", 2, samples, rate: 48000));
        p.Tracks[0].SourceFrames.Should().Be(88200);
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        var offset = (int)l.Tracks[0].AudioFrameOffset;
        var peak = Enumerable.Range(offset + 1000, 80000)
            .Max(n => Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(n * 4))));
        peak.Should().BeInRange(16300, 16420, "a 0.5 full-scale sine keeps its level through the float resampler");
        LastFramesAreSound(bytes, offset + 88200).Should().BeTrue("the resampler output fills the whole track");
    }

    [SkippableFact]
    public void Build_Flac24_96k_FillsTheWholeTrack()
    {
        var p = Project(Fixture("flac24_96k.flac"));
        var l = DiscLayoutBuilder.Build(p);

        using var image = Build(p, l);
        var bytes = ReadAll(image);

        LastFramesAreSound(bytes, (int)(l.Tracks[0].AudioFrameOffset + p.Tracks[0].SourceFrames)).Should().BeTrue();
    }

    [SkippableFact]
    public void Build_BitExactTrackLengthChanged_Throws()
    {
        RequireFfmpeg();
        var p = Project(WriteWav("x.wav", 2, Sine(0.5, 5)));
        p.Tracks[0].SourceFrames -= 1;
        var l = DiscLayoutBuilder.Build(p);

        var act = () => Build(p, l);

        act.Should().Throw<UnsupportedAudioException>().Which.Reason.Should().Be(UnsupportedAudioReason.Changed);
        Directory.GetFiles(_temp, "*.mbimg").Should().BeEmpty();
    }

    [SkippableFact]
    public void Build_ProcessedButNotResampledLengthChanged_ThrowsOnOneFrame()
    {
        RequireFfmpeg();
        var p = Project(WriteWav("x.wav", 2, Sine(0.5, 5)));
        p.Tracks[0].SourceFrames += 1;
        var l = DiscLayoutBuilder.Build(p);

        // Album gain sends the 44.1 kHz source through the float path, without resampling.
        var act = () => Build(p, l, ReplayGainMode.Album);

        act.Should().Throw<UnsupportedAudioException>().Which.Reason.Should().Be(UnsupportedAudioReason.Changed);
    }

    [SkippableFact]
    public void Build_ResampledTrackLengthChanged_Throws()
    {
        var p = Project(Fixture("flac24_96k.flac"));
        p.Tracks[0].SourceFrames += 2 * Fps;
        var l = DiscLayoutBuilder.Build(p);

        var act = () => Build(p, l);

        act.Should().Throw<UnsupportedAudioException>().Which.Reason.Should().Be(UnsupportedAudioReason.Changed);
    }

    [SkippableFact]
    public void Probe_CleanFiles_HaveNoDamagedFrames()
    {
        AudioProbe.Probe(Fixture("mp3_lame.mp3")).DamagedFrames.Should().Be(0);
        AudioProbe.Probe(Fixture("wma.wma")).DamagedFrames.Should().Be(0);
    }

    [SkippableFact]
    public void Probe_Mp3WithDamagedFrame_AcceptedAndCounted()
    {
        var bytes = File.ReadAllBytes(Fixture("mp3_lame.mp3"));
        var path = Path.Combine(_temp, "damaged.mp3");
        DamageMp3Frame(bytes, frameIndex: 40);
        File.WriteAllBytes(path, bytes);

        var info = AudioProbe.Probe(path);

        info.DamagedFrames.Should().BeGreaterThan(0);
    }

    [Fact]
    public void AvailableBytes_TempFolder_IsKnownAndPositive() =>
        MusicBurner.Core.IO.DiskSpace.AvailableBytes(_temp).Should().BePositive();

    // ------------------------------------------------------------------ Dither (no FFmpeg)

    [Fact]
    public void TpdfDither_SameSeedSameOutput_NoiseWithinOneLsb()
    {
        var a = new TpdfDither(42);
        var b = new TpdfDither(42);
        var xs = Enumerable.Range(0, 1000).Select(_ => a.Quantize(0f)).ToArray();
        var ys = Enumerable.Range(0, 1000).Select(_ => b.Quantize(0f)).ToArray();

        ys.Should().Equal(xs);
        xs.Should().OnlyContain(v => v >= -1 && v <= 1);
        xs.Distinct().Count().Should().BeGreaterThan(1);
        new TpdfDither(1).Quantize(2f).Should().Be(short.MaxValue);
        new TpdfDither(1).Quantize(-2f).Should().Be(short.MinValue);
    }

    // ------------------------------------------------------------------ Helpers

    private static void RequireFfmpeg() =>
        Skip.IfNot(OperatingSystem.IsWindows(), "FFmpeg binaries are only built for win-x64 in v1.");

    private static string Fixture(string name)
    {
        RequireFfmpeg();
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", name);
        Skip.IfNot(File.Exists(path), $"Fixture {name} missing: run tests/MusicBurner.Audio.Tests/fixtures/make.sh.");
        return path;
    }

    private static BurnProject Project(params string[] files) => Project(files, seed: 0);

    private static BurnProject Project(string file, int seed) => Project([file], seed);

    private static BurnProject Project(string[] files, int seed)
    {
        var p = new BurnProject { DitherSeed = seed };
        foreach (var f in files)
        {
            p.Tracks.Add(new TrackItem { SourcePath = f, SourceFrames = AudioProbe.Probe(f).Frames44k });
        }

        return p;
    }

    private FilePcmImage Build(BurnProject p, DiscLayout l, ReplayGainMode mode = ReplayGainMode.Off) =>
        PcmImageBuilder.Build(p, l, new PipelineOptions(mode), _temp, null, CancellationToken.None);

    private byte[] HashOf(BurnProject p)
    {
        using var image = Build(p, DiscLayoutBuilder.Build(p));
        return SHA256.HashData(ReadAll(image));
    }

    private static byte[] ReadAll(FilePcmImage image)
    {
        var bytes = new byte[image.TotalFrames * 4];
        var done = 0;
        while (done < bytes.Length)
        {
            var n = image.Read(done / 4, bytes.AsSpan(done, Math.Min(1 << 20, bytes.Length - done)));
            n.Should().BePositive();
            done += n;
        }

        return bytes;
    }

    /// <summary>True if each of the 4 frames before <paramref name="endFrame"/> has a non-zero sample.</summary>
    private static bool LastFramesAreSound(byte[] bytes, int endFrame) =>
        Enumerable.Range(endFrame - 4, 4).All(n => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(n * 4)) != 0);

    /// <summary>
    /// Walks the MPEG-1 Layer III frames from the start of the file and fills the side info of
    /// frame number <paramref name="frameIndex"/> with 0xFF (big_values out of range).
    /// </summary>
    private static void DamageMp3Frame(byte[] bytes, int frameIndex)
    {
        int[] bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int[] rates = [44100, 48000, 32000];
        var i = 0;
        for (var n = 0; n <= frameIndex; n++)
        {
            if (bytes[i] != 0xFF || (bytes[i + 1] & 0xFE) != 0xFA)
            {
                throw new InvalidDataException($"No MPEG-1 Layer III frame at {i}.");
            }

            if (n == frameIndex)
            {
                bytes.AsSpan(i + 4, 32).Fill(0xFF);
                return;
            }

            var b2 = bytes[i + 2];
            i += 144000 * bitrates[b2 >> 4] / rates[(b2 >> 2) & 3] + ((b2 >> 1) & 1);
        }
    }

    private static float[] ToFloat(ReadOnlySpan<byte> s16)
    {
        var result = new float[s16.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = BinaryPrimitives.ReadInt16LittleEndian(s16[(2 * i)..]) / 32768f;
        }

        return result;
    }

    /// <summary>Interleaved stereo 1 kHz sine at 44.1 kHz.</summary>
    private static short[] Sine(double amplitude, int seconds)
    {
        var frames = seconds * 44100;
        var samples = new short[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            samples[2 * i] = samples[2 * i + 1] = (short)Math.Round(amplitude * 32767 * Math.Sin(2 * Math.PI * 1000 * i / 44100.0));
        }

        return samples;
    }

    private string WriteWav(string name, int channels, short[] interleaved, int rate = 44100)
    {
        var path = Path.Combine(_temp, name);
        var data = interleaved.Length * 2;
        var bytes = new byte[44 + data];
        var s = bytes.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + data);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], rate * 2 * channels);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], (short)(2 * channels));
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], data);
        for (var i = 0; i < interleaved.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(s[(44 + 2 * i)..], interleaved[i]);
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Payload of the "data" chunk of a RIFF/WAVE file.</summary>
    private static byte[] WavData(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 4));
            if (bytes.AsSpan(pos, 4).SequenceEqual("data"u8))
            {
                return bytes.AsSpan(pos + 8, size).ToArray();
            }

            pos += 8 + size + (size & 1);
        }

        throw new InvalidDataException($"No data chunk in {path}.");
    }

    /// <summary>ASF Header Object with a File Properties-like filler and, optionally, an encryption object.</summary>
    private static byte[] SyntheticAsfHeader(Guid? encryption)
    {
        using var ms = new MemoryStream();
        var children = new List<(Guid Id, byte[] Body)>
        {
            (new Guid("8CABDCA1-A947-11CF-8EE4-00C00C205365"), new byte[80]), // File Properties Object.
        };
        if (encryption is { } id)
        {
            children.Add((id, new byte[16]));
        }

        var size = 30 + children.Sum(c => 24 + c.Body.Length);
        var head = new byte[30];
        AsfDrmDetector.HeaderObject.ToByteArray().CopyTo(head, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(16), (ulong)size);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(24), (uint)children.Count);
        head[28] = 1;
        head[29] = 2;
        ms.Write(head);
        foreach (var (childId, body) in children)
        {
            var obj = new byte[24];
            childId.ToByteArray().CopyTo(obj, 0);
            BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(16), (ulong)(24 + body.Length));
            ms.Write(obj);
            ms.Write(body);
        }

        ms.Write(new byte[64]); // Start of a (bogus) Data Object.
        return ms.ToArray();
    }
}
