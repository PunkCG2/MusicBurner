using Microsoft.Win32.SafeHandles;
using MusicBurner.Core.Audio;

namespace MusicBurner.Audio;

/// <summary>
/// Full-disc PCM image stored in a temporary <c>*.mbimg</c> file (s16le stereo, frame 0 = LBA −150).
/// The file is opened with delete-on-close and is also deleted explicitly by <see cref="Dispose"/>.
/// <see cref="Read"/> uses positional I/O and is safe to call from several threads.
/// </summary>
public sealed class FilePcmImage : IPcmImage, IDisposable
{
    /// <summary>Bytes per stereo 16-bit frame.</summary>
    public const int BytesPerFrame = 4;

    private readonly SafeFileHandle _handle;
    private int _disposed;

    internal FilePcmImage(SafeFileHandle handle, string path, long totalFrames)
    {
        _handle = handle;
        FilePath = path;
        TotalFrames = totalFrames;
    }

    /// <summary>Location of the image file.</summary>
    public string FilePath { get; }

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <inheritdoc />
    public int Read(long frameOffset, Span<byte> dest)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfNegative(frameOffset);
        if (dest.Length % BytesPerFrame != 0)
        {
            throw new ArgumentException("Destination length must be a multiple of 4 bytes.", nameof(dest));
        }

        if (frameOffset >= TotalFrames)
        {
            return 0;
        }

        var frames = Math.Min(dest.Length / BytesPerFrame, TotalFrames - frameOffset);
        var target = dest[..(int)(frames * BytesPerFrame)];
        var fileOffset = frameOffset * BytesPerFrame;
        var done = 0;
        while (done < target.Length)
        {
            var n = RandomAccess.Read(_handle, target[done..], fileOffset + done);
            if (n <= 0)
            {
                throw new IOException($"Unexpected end of the disc image '{FilePath}'.");
            }

            done += n;
        }

        return done;
    }

    /// <summary>Closes and deletes the image file.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _handle.Dispose();
        TryDelete(FilePath);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: delete-on-close normally removed it already.
        }
    }
}
