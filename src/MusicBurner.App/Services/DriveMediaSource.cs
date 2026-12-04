using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Services;

/// <summary>
/// Reads the medium of a drive: opens a transport, queries it with that drive's <see cref="IMediaInfoProvider"/> and
/// closes it. <c>MediaInfoProvider</c> caches its CD-Text probe per medium without any drive identity, so the real
/// composition gives every drive its own provider instance (<see cref="For"/>).
/// </summary>
public sealed class DriveMediaSource
{
    private readonly Func<DriveId, IMediaInfoProvider> _create;
    private readonly Dictionary<string, IMediaInfoProvider> _providers = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>One provider per drive, created on first use by <paramref name="createPerDrive"/>.</summary>
    public DriveMediaSource(IDriveWatcher drives, Func<DriveId, IMediaInfoProvider> createPerDrive)
    {
        Drives = drives;
        _create = createPerDrive;
    }

    /// <summary>The same provider for every drive (demo and tests).</summary>
    public DriveMediaSource(IDriveWatcher drives, IMediaInfoProvider shared)
        : this(drives, _ => shared)
    {
    }

    /// <summary>Drive enumeration.</summary>
    public IDriveWatcher Drives { get; }

    /// <summary>The provider of <paramref name="drive"/>.</summary>
    public IMediaInfoProvider For(DriveId drive)
    {
        lock (_lock)
        {
            if (!_providers.TryGetValue(drive.Id, out var p))
            {
                p = _create(drive);
                _providers[drive.Id] = p;
            }

            return p;
        }
    }

    /// <summary>The recorder chosen in <paramref name="settings"/>, else the first present; null without drives.</summary>
    public DriveId? Select(AppSettings settings)
    {
        var list = Drives.Drives;
        return list.FirstOrDefault(d => d.Id == settings.DriveId) ?? list.FirstOrDefault();
    }

    /// <summary>Blocking query of <paramref name="drive"/>. Any drive or transport failure means "no usable medium" (null).</summary>
    public MediaInfo? Query(DriveId drive)
    {
        try
        {
            using var t = Drives.Open(drive);
            if (Flags is { } flags && !flags.Knows(drive)) LearnIdentity(flags, drive, t);
            return For(drive).Query(t);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"Medium query of {drive.DisplayName} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Per-drive simulation flags: the drive identity (INQUIRY) is learned on the first query.</summary>
    public DriveFlags? Flags { get; init; }

    private static void LearnIdentity(DriveFlags flags, DriveId drive, IMmcTransport t)
    {
        try
        {
            if (DriveFlags.ReadIdentity(t) is { } id) flags.Learn(drive, id);
        }
        catch (OpticalException ex)
        {
            System.Diagnostics.Trace.TraceWarning($"INQUIRY of {drive.DisplayName} failed: {ex.Message}");
        }
    }

    /// <summary>Value equality of two media (the speed lists compared element by element).</summary>
    public static bool SameMedia(MediaInfo? a, MediaInfo? b) =>
        ReferenceEquals(a, b)
        || (a is not null && b is not null
            && a with { WriteSpeedsX = NoSpeeds } == b with { WriteSpeedsX = NoSpeeds }
            && a.WriteSpeedsX.SequenceEqual(b.WriteSpeedsX));

    private static readonly int[] NoSpeeds = [];
}
