using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Services;

/// <summary>Result of <see cref="DriveMediaSource.Check"/>.</summary>
/// <param name="Present">A medium is loaded (null: the drive did not say).</param>
/// <param name="Changed">The drive reported a media event or a unit attention since the last check.</param>
public sealed record MediaCheck(bool? Present, bool Changed);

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
    private IMmcTransport? _checkTransport;
    private string? _checkDriveId;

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

    /// <summary>
    /// Cheap medium check for polling: TEST UNIT READY (no retries) and GET EVENT STATUS NOTIFICATION (media class).
    /// Null when the drive could not be asked. Never sends MODE SELECT. The transport stays open between checks of the
    /// same drive (opening one costs a thread and a COM recorder); it is closed on any failure, when another drive is
    /// checked, and by <see cref="ReleaseCheckTransport"/>. Call it from one thread at a time (the monitor's gate).
    /// </summary>
    public MediaCheck? Check(DriveId drive)
    {
        try
        {
            var dev = new MusicBurner.Optical.Mmc.MmcDevice(CheckTransport(drive));
            bool? present = null;
            var changed = false;
            try
            {
                dev.TestUnitReady();
                present = true;
            }
            catch (OpticalException ex) when (ex.Sense is { Asc: 0x3A })
            {
                present = false;
            }
            catch (OpticalException ex) when (ex.Sense is { Key: 6 } or { Key: 2, Asc: 0x04 })
            {
                // UNIT ATTENTION (medium may have changed, reset) or becoming ready: read the medium again.
                changed = true;
            }

            try
            {
                // Event header: byte 2 bit 7 = NEA (no event available), bits 0–2 = class (4 = media). Media event
                // descriptor: byte 4 bits 0–3 = event code (0 = no change), byte 5 bit 1 = media present.
                var e = dev.GetMediaEventStatus();
                if (e.Length >= 6 && (e[2] & 0x80) == 0 && (e[2] & 0x07) == 4)
                {
                    if ((e[4] & 0x0F) != 0) changed = true;
                    present ??= (e[5] & 0x02) != 0;
                }
            }
            catch (OpticalException)
            {
                // GET EVENT STATUS NOTIFICATION is optional (polled mode); TEST UNIT READY alone decides.
            }

            return new MediaCheck(present, changed);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReleaseCheckTransport(); // A drive that failed (unplugged, reset) is opened afresh next time.
            System.Diagnostics.Trace.TraceWarning($"Medium check of {drive.DisplayName} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Closes the transport <see cref="Check"/> keeps open: before something else uses the drive (burn, rip,
    /// playback), when the drive list changes (an unplugged drive must not stay open) and on shutdown. Not while a
    /// <see cref="Check"/> runs.
    /// </summary>
    public void ReleaseCheckTransport()
    {
        IMmcTransport? t;
        lock (_lock)
        {
            t = _checkTransport;
            _checkTransport = null;
            _checkDriveId = null;
        }

        t?.Dispose();
    }

    private IMmcTransport CheckTransport(DriveId drive)
    {
        lock (_lock)
        {
            if (_checkTransport is not null && _checkDriveId == drive.Id) return _checkTransport;
        }

        ReleaseCheckTransport();
        var t = Drives.Open(drive);
        lock (_lock)
        {
            _checkTransport = t;
            _checkDriveId = drive.Id;
        }

        return t;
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
