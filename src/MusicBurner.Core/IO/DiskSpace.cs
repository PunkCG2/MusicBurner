namespace MusicBurner.Core.IO;

/// <summary>Free space of the volume a folder is on (one implementation for the burn image, its temp folder and the rip).</summary>
public static class DiskSpace
{
    /// <summary>
    /// Free bytes on the drive of <paramref name="directory"/>'s path root (drive letter on Windows, "/" on Unix).
    /// Null when unknown: UNC paths (<c>\\server\share</c> or <c>//server/share</c>), a drive that is not ready, or a
    /// path that cannot be resolved. Folder mount points are not resolved. Never throws.
    /// </summary>
    public static long? AvailableBytes(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root) || IsUnc(root))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsUnc(string root) =>
        root.StartsWith(@"\\", StringComparison.Ordinal) || root.StartsWith("//", StringComparison.Ordinal);
}

/// <summary>Best-effort file deletion for temporary files.</summary>
public static class QuietFile
{
    /// <summary>
    /// Deletes <paramref name="path"/> if it exists. Returns null when it is gone (or <paramref name="path"/> is null),
    /// or the error message when it could not be deleted (in use, protected). Never throws for those.
    /// </summary>
    public static string? TryDelete(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            File.Delete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
