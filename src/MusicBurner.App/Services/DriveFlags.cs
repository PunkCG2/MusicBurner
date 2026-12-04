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
    private readonly ConcurrentDictionary<string, string> _identities = new(StringComparer.Ordinal);

    /// <summary>Raised after a flag changed.</summary>
    public event EventHandler? Changed;

    /// <summary>True once the identity of <paramref name="drive"/> was read.</summary>
    public bool Knows(DriveId drive) => _identities.ContainsKey(drive.Id);

    /// <summary>Records the identity of <paramref name="drive"/> (thread-safe).</summary>
    public void Learn(DriveId drive, string identity)
    {
        if (_identities.TryAdd(drive.Id, identity)) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the identity with INQUIRY (vendor|product|revision), or null when the drive reports none.</summary>
    public static string? ReadIdentity(IMmcTransport t)
    {
        var inq = new MmcDevice(t).Inquiry();
        return FromInquiry(inq);
    }

    /// <summary>Identity from INQUIRY data: bytes 8–15 vendor, 16–31 product, 32–35 revision; null when all blank.</summary>
    public static string? FromInquiry(ReadOnlySpan<byte> inq)
    {
        static string Field(ReadOnlySpan<byte> d, int from, int len) =>
            d.Length < from + len ? "" : Encoding.ASCII.GetString(d.Slice(from, len)).Trim('\0', ' ');
        var vendor = Field(inq, 8, 8);
        var product = Field(inq, 16, 16);
        var revision = Field(inq, 32, 4);
        return vendor.Length + product.Length + revision.Length == 0 ? null : $"{vendor}|{product}|{revision}";
    }

    /// <summary>Key under which <paramref name="drive"/> is stored.</summary>
    public string IdentityOf(DriveId drive) => _identities.TryGetValue(drive.Id, out var i) ? i : "id:" + drive.Id;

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
