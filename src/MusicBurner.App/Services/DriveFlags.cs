using System.Collections.Concurrent;
using System.Text;
using MusicBurner.App.Settings;
using MusicBurner.Optical;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.App.Services;

/// <summary>
/// Per-drive simulation safety (spec §9.3), persisted in the settings and keyed by the drive's identity
/// (INQUIRY vendor + product + firmware revision), so it survives restarts and drive letter changes:
/// <list type="bullet">
/// <item>a drive that ignored Test Write (it burned the disc for real) never offers simulation again;</item>
/// <item>a drive whose simulation left the disc blank is "confirmed": no warning before its next simulations.</item>
/// </list>
/// The identity is learned (INQUIRY) the first time the drive's medium is read; until then the IMAPI id is used.
/// Mutating methods write the settings: call them on the UI thread.
/// </summary>
public sealed class DriveFlags(AppSettings settings, Action? save = null)
{
    private readonly ConcurrentDictionary<string, DriveIdentity> _identities = new(StringComparer.Ordinal);

    /// <summary>Raised after a flag changed.</summary>
    public event EventHandler? Changed;

    /// <summary>True once the identity of <paramref name="drive"/> was read.</summary>
    public bool Knows(DriveId drive) => _identities.ContainsKey(drive.Id);

    /// <summary>Records the identity of <paramref name="drive"/> (thread-safe).</summary>
    public void Learn(DriveId drive, DriveIdentity identity)
    {
        if (_identities.TryAdd(drive.Id, identity)) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the identity with INQUIRY, or null when the drive reports none.</summary>
    public static DriveIdentity? ReadIdentity(IMmcTransport t) => DriveIdentity.Parse(new MmcDevice(t).Inquiry());

    /// <summary>Key under which <paramref name="drive"/> is stored.</summary>
    public string IdentityOf(DriveId drive) => _identities.TryGetValue(drive.Id, out var i) ? i.FullKey : "id:" + drive.Id;

    /// <summary>
    /// Key of <paramref name="drive"/>'s model (<see cref="DriveIdentity.ModelKey"/>, <c>vendor|product</c>): the read
    /// offset is saved under it, shared by every firmware. The IMAPI id while the identity is unknown.
    /// </summary>
    public string ModelKeyOf(DriveId drive) =>
        _identities.TryGetValue(drive.Id, out var i) && i.ModelKey.Length > 0 ? i.ModelKey : "id:" + drive.Id;

    /// <summary>The simulation may be offered for <paramref name="drive"/> (null: no drive, nothing to hide).</summary>
    public bool TestWriteAvailable(DriveId? drive) =>
        drive is null || !settings.TestWriteNotHonoredDrives.Contains(IdentityOf(drive), StringComparer.Ordinal);

    /// <summary>A simulation on <paramref name="drive"/> already left the disc blank.</summary>
    public bool TestWriteConfirmed(DriveId drive) =>
        settings.TestWriteConfirmedDrives.Contains(IdentityOf(drive), StringComparer.Ordinal);

    /// <summary>The drive ignored Test Write: hide simulation for it from now on (persisted) and turn simulation off.</summary>
    public void MarkTestWriteNotHonored(DriveId drive)
    {
        var id = IdentityOf(drive);
        if (!settings.TestWriteNotHonoredDrives.Contains(id, StringComparer.Ordinal)) settings.TestWriteNotHonoredDrives.Add(id);
        settings.TestWriteConfirmedDrives.RemoveAll(x => x == id);
        settings.TestWrite = false;
        save?.Invoke();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The drive honoured Test Write (the disc stayed blank): no warning before its next simulations.</summary>
    public void MarkTestWriteConfirmed(DriveId drive)
    {
        var id = IdentityOf(drive);
        if (settings.TestWriteConfirmedDrives.Contains(id, StringComparer.Ordinal)) return;
        settings.TestWriteConfirmedDrives.Add(id);
        save?.Invoke();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
