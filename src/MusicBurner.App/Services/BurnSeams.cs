using MusicBurner.Audio;
using MusicBurner.Core.Audio;
using MusicBurner.Core.Layout;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace MusicBurner.App.Services;

/// <summary>A PCM image that deletes its temporary file when disposed.</summary>
public interface IDisposablePcmImage : IPcmImage, IDisposable;

/// <summary>Builds the temporary disc image (spec §8); seam over <see cref="PcmImageBuilder"/>.</summary>
public interface IPcmImageFactory
{
    /// <summary>Folder of the temporary images.</summary>
    string TempDirectory { get; }

    /// <summary>Bytes the image of <paramref name="layout"/> needs.</summary>
    long RequiredBytes(DiscLayout layout);

    /// <summary>Free bytes in <see cref="TempDirectory"/>, or null when unknown (UNC path, error).</summary>
    long? AvailableBytes();

    /// <summary>Decodes the project into a new image; <paramref name="progress"/> in [0, 1].</summary>
    IDisposablePcmImage Build(BurnProject p, DiscLayout layout, PipelineOptions options, IProgress<double>? progress,
                              CancellationToken ct);
}

/// <summary>Real image factory: <see cref="PcmImageBuilder"/> in <c>%TEMP%\MusicBurner</c>.</summary>
public sealed class PcmImageFactory(string? tempDirectory = null) : IPcmImageFactory
{
    /// <inheritdoc />
    public string TempDirectory { get; } = tempDirectory ?? Path.Combine(Path.GetTempPath(), "MusicBurner");

    /// <inheritdoc />
    public long RequiredBytes(DiscLayout layout) => PcmImageBuilder.RequiredBytes(layout);

    /// <inheritdoc />
    public long? AvailableBytes()
    {
        try
        {
            Directory.CreateDirectory(TempDirectory);
            var root = Path.GetPathRoot(Path.GetFullPath(TempDirectory));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public IDisposablePcmImage Build(BurnProject p, DiscLayout layout, PipelineOptions options, IProgress<double>? progress,
                                     CancellationToken ct) =>
        new Owned(PcmImageBuilder.Build(p, layout, options, TempDirectory, progress, ct));

    /// <summary>Deletes leftovers of earlier runs (a crash or a kill skips <c>DeleteOnClose</c> only rarely).</summary>
    public void DeleteStale()
    {
        try
        {
            if (!Directory.Exists(TempDirectory)) return;
            foreach (var f in Directory.EnumerateFiles(TempDirectory, "*" + PcmImageBuilder.ImageExtension))
            {
                try
                {
                    File.Delete(f);
                }
                catch (IOException)
                {
                    // In use by another running instance.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class Owned(FilePcmImage inner) : IDisposablePcmImage
    {
        public long TotalFrames => inner.TotalFrames;

        public int Read(long frameOffset, Span<byte> dest) => inner.Read(frameOffset, dest);

        public void Dispose() => inner.Dispose();
    }
}

/// <summary>Medium handling around a burn: post-burn refresh (spec §9.5 step 0) and eject.</summary>
public interface IDiscHandling
{
    /// <summary>Releases exclusive access and waits for a TOC; <see cref="RefreshResult.NeedsReload"/> asks for a reload.</summary>
    RefreshResult Refresh(IMmcTransport t, CancellationToken ct);

    /// <summary>Opens the tray (START STOP UNIT, LoEj = 1).</summary>
    void Eject(IMmcTransport t);
}

/// <summary>Real handling over the MMC engine.</summary>
public sealed class MmcDiscHandling : IDiscHandling
{
    /// <summary>How long a just-burned disc may take to show its TOC before a reload is requested.</summary>
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(90);

    /// <inheritdoc />
    public RefreshResult Refresh(IMmcTransport t, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        return MediaRefresher.Refresh(new MmcDevice(t), RefreshTimeout, Thread.Sleep, () => sw.Elapsed, ct);
    }

    /// <inheritdoc />
    public void Eject(IMmcTransport t) => new MmcDevice(t).StartStop(eject: true);
}

/// <summary>
/// Drives that did not honour Test Write during this session (spec §9.3): the simulation option is hidden for them
/// until the app restarts.
/// </summary>
public sealed class SessionDriveFlags
{
    private readonly HashSet<string> _noTestWrite = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>Raised after a drive was flagged.</summary>
    public event EventHandler? Changed;

    /// <summary>True when <paramref name="driveId"/> may offer simulation.</summary>
    public bool TestWriteAvailable(string? driveId)
    {
        if (driveId is null) return true;
        lock (_lock) return !_noTestWrite.Contains(driveId);
    }

    /// <summary>Hides simulation for <paramref name="driveId"/> for the rest of the session.</summary>
    public void MarkTestWriteNotHonored(string driveId)
    {
        lock (_lock)
        {
            if (!_noTestWrite.Add(driveId)) return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
