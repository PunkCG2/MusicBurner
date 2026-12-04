using System.Text;
using MusicBurner.Optical;

namespace MusicBurner.Platform.Windows.Tests;

/// <summary>
/// Hardware tests against a real optical drive (reference: HL-DT-ST DVD+-RW GU90N).
/// They are skipped when no drive is present, and CI can exclude them with <c>--filter HW!=true</c>.
/// </summary>
[Trait("HW", "true")]
public class ImapiTransportTests
{
    private static readonly TimeSpan Timeout10s = TimeSpan.FromSeconds(10);

    [SkippableFact]
    public void Execute_Inquiry_ReturnsHlDtSt()
    {
        using var transport = HwDrive.OpenOrSkip();
        byte[] cdb = [0x12, 0x00, 0x00, 0x00, 0x24, 0x00];
        var data = new byte[36];

        var result = transport.Execute(cdb, data, ReadOnlySpan<byte>.Empty, Timeout10s);

        result.Ok.Should().BeTrue();
        result.BytesTransferred.Should().BeGreaterThanOrEqualTo(16);
        Encoding.ASCII.GetString(data, 8, 8).Should().Be("HL-DT-ST");
    }

    [SkippableFact]
    public void MaxTransferBytes_IsPositiveAndAtMost64K()
    {
        using var transport = HwDrive.OpenOrSkip();
        transport.MaxTransferBytes.Should().BeInRange(2352, 65536);
    }

    [SkippableFact]
    public void Execute_TestUnitReady_DoesNotThrow()
    {
        using var transport = HwDrive.OpenOrSkip();
        byte[] cdb = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

        var result = transport.Execute(cdb, Span<byte>.Empty, ReadOnlySpan<byte>.Empty, Timeout10s);

        // Ready (disc loaded) or NOT READY with sense (empty tray / becoming ready): never an exception.
        if (!result.Ok)
        {
            result.Sense.Key.Should().Be(0x02);
        }
    }

    [SkippableFact]
    public void DriveWatcher_DisplayName_HasVendorProductAndVolume()
    {
        using var watcher = new ImapiDriveWatcher();
        Skip.If(watcher.Drives.Count == 0, "No optical drive present.");

        watcher.UsesEvents.Should().BeTrue("MsftDiscMaster2 exposes DDiscMaster2Events");
        var drive = watcher.Drives.FirstOrDefault(d => d.DisplayName.StartsWith("HL-DT-ST", StringComparison.Ordinal))
            ?? watcher.Drives[0];
        drive.DisplayName.Should().MatchRegex(@"^\S.* \([A-Z]:\\\)$");
        drive.Id.Should().NotBeNullOrWhiteSpace();
    }
}

/// <summary>Locates the reference drive through <see cref="ImapiDriveWatcher"/>, or skips the test.</summary>
internal static class HwDrive
{
    public static DriveId FindOrSkip()
    {
        var watcher = new ImapiDriveWatcher();
        try
        {
            var drives = watcher.Drives;
            Skip.If(drives.Count == 0, "No optical drive present.");
            return drives.FirstOrDefault(d => d.DisplayName.StartsWith("HL-DT-ST", StringComparison.Ordinal))
                ?? drives[0];
        }
        finally
        {
            watcher.Dispose();
        }
    }

    public static IMmcTransport OpenOrSkip()
    {
        var id = FindOrSkip();
        using var watcher = new ImapiDriveWatcher();
        return watcher.Open(id);
    }
}
