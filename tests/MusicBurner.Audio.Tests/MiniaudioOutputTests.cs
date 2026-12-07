using MusicBurner.Audio.Native;
using MusicBurner.Audio.Playback;

namespace MusicBurner.Audio.Tests;

/// <summary>
/// Uses miniaudio's null backend, which consumes samples in real time without a sound card.
/// Only win-x64 binaries are shipped in v1; on other platforms these tests are skipped.
/// </summary>
public class MiniaudioOutputTests
{
    /// <summary>Pinned in native/miniaudio/build-win-x64.sh and native/miniaudio/README.md.</summary>
    private const string PinnedVersion = "0.11.26";

    [SkippableFact]
    public void Loader_reports_pinned_version()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "mbaudio is only built for win-x64 in v1.");

        MiniaudioLoader.EnsureLoaded().Should().Be(PinnedVersion);
    }

    [SkippableFact]
    public void Null_backend_pulls_samples()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "mbaudio is only built for win-x64 in v1.");

        long frames = 0;
        using var output = new MiniaudioOutput(nullBackend: true);

        output.Start(buffer => Interlocked.Add(ref frames, buffer.Length / 2));
        output.IsRunning.Should().BeTrue();
        Thread.Sleep(300);
        output.Stop();

        output.IsRunning.Should().BeFalse();
        var afterStop = Interlocked.Read(ref frames);
        afterStop.Should().BeGreaterThan(0);
        Thread.Sleep(100);
        Interlocked.Read(ref frames).Should().Be(afterStop);
    }

    [SkippableFact]
    public void Stop_then_start_again_works()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "mbaudio is only built for win-x64 in v1.");

        long first = 0;
        long second = 0;
        using var output = new MiniaudioOutput(nullBackend: true);

        output.Start(buffer => Interlocked.Add(ref first, buffer.Length / 2));
        Thread.Sleep(150);
        output.Stop();
        var firstTotal = Interlocked.Read(ref first);

        output.Start(buffer => Interlocked.Add(ref second, buffer.Length / 2));
        Thread.Sleep(300);
        output.Stop();

        firstTotal.Should().BeGreaterThan(0);
        Interlocked.Read(ref first).Should().Be(firstTotal, "the first callback is not called after Stop");
        Interlocked.Read(ref second).Should().BeGreaterThan(0);
    }

    [SkippableFact]
    public void Fill_receives_whole_stereo_frames_and_null_backend_raises_no_device_lost()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "mbaudio is only built for win-x64 in v1.");

        var oddLength = 0;
        var lost = 0;
        using var output = new MiniaudioOutput(nullBackend: true);
        output.DeviceLost += (_, _) => Interlocked.Increment(ref lost);

        output.Start(buffer =>
        {
            if (buffer.Length % 2 != 0)
            {
                Interlocked.Increment(ref oddLength);
            }
            buffer.Fill(1);
        });
        Thread.Sleep(150);
        output.Stop();
        output.Dispose();
        Thread.Sleep(50);

        oddLength.Should().Be(0);
        lost.Should().Be(0, "stops requested by the app are not device losses");
    }

    [SkippableFact]
    public void Start_after_dispose_throws()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "mbaudio is only built for win-x64 in v1.");

        var output = new MiniaudioOutput(nullBackend: true);
        output.Dispose();

        var act = () => output.Start(_ => { });

        act.Should().Throw<ObjectDisposedException>();
    }
}
