using MusicBurner.App.Services;
using MusicBurner.Audio;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Verify;

namespace MusicBurner.App.Fakes;

/// <summary>Demo eraser: waits <see cref="Duration"/> and erases nothing.</summary>
public sealed class FakeEraser : IDiscEraser
{
    /// <summary>Simulated time.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Number of erases.</summary>
    public int Count { get; private set; }

    /// <inheritdoc />
    public void QuickErase(IMmcTransport t, CancellationToken ct)
    {
        Count++;
        ct.WaitHandle.WaitOne(Duration);
        ct.ThrowIfCancellationRequested();
    }
}

/// <summary>Demo image factory: a silent image with no file behind it; plenty of free space.</summary>
public sealed class FakeImageFactory : IPcmImageFactory
{
    /// <summary>Images built so far.</summary>
    public List<FakeImage> Built { get; } = [];

    /// <summary>Free bytes reported (null = unknown).</summary>
    public long? Available { get; set; } = 100L * 1024 * 1024 * 1024;

    /// <summary>Thrown by <see cref="Build"/> when set.</summary>
    public Exception? BuildError { get; set; }

    /// <inheritdoc />
    public string TempDirectory => Path.GetTempPath();

    /// <inheritdoc />
    public long RequiredBytes(DiscLayout layout) => (layout.LeadOutLba + 150) * DiscLayoutBuilder.FramesPerSector * 4L;

    /// <inheritdoc />
    public long? AvailableBytes() => Available;

    /// <inheritdoc />
    public IDisposablePcmImage Build(BurnProject p, DiscLayout layout, PipelineOptions options, IProgress<double>? progress,
                                     CancellationToken ct)
    {
        if (BuildError is not null) throw BuildError;
        progress?.Report(1);
        var image = new FakeImage((layout.LeadOutLba + 150) * DiscLayoutBuilder.FramesPerSector);
        Built.Add(image);
        return image;
    }
}

/// <summary>Silent in-memory image that records its disposal.</summary>
public sealed class FakeImage(long totalFrames) : IDisposablePcmImage
{
    /// <inheritdoc />
    public long TotalFrames { get; } = totalFrames;

    /// <summary>The image was disposed (its file would be deleted).</summary>
    public bool Disposed { get; private set; }

    /// <inheritdoc />
    public int Read(long frameOffset, Span<byte> dest)
    {
        var frames = (int)Math.Clamp(TotalFrames - frameOffset, 0, dest.Length / 4);
        dest[..(frames * 4)].Clear();
        return frames * 4;
    }

    /// <inheritdoc />
    public void Dispose() => Disposed = true;
}

/// <summary>Demo medium handling: the TOC is always there; eject is counted.</summary>
public sealed class FakeDiscHandling : IDiscHandling
{
    /// <summary>Results returned by successive <see cref="Refresh"/> calls; then <see cref="RefreshResult.TocReady"/>.</summary>
    public Queue<RefreshResult> RefreshResults { get; } = new();

    /// <summary>Number of ejects.</summary>
    public int EjectCount { get; private set; }

    /// <summary>Called on every eject (tests swap the medium here).</summary>
    public Action? OnEject { get; set; }

    /// <inheritdoc />
    public RefreshResult Refresh(IMmcTransport t, CancellationToken ct) =>
        RefreshResults.Count > 0 ? RefreshResults.Dequeue() : RefreshResult.TocReady;

    /// <inheritdoc />
    public void Eject(IMmcTransport t)
    {
        EjectCount++;
        OnEject?.Invoke();
    }
}
