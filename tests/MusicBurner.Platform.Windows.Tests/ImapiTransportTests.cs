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
    public void AcquireExclusive_NonAdmin_Succeeds()
    {
        Skip.If(IsElevated(), "Run from a non-elevated console: this test proves access without admin rights.");
        using var transport = HwDrive.OpenOrSkip();

        transport.AcquireExclusive("MusicBurner.Tests");
        try
        {
            // The drive still answers commands while we hold it.
            var data = new byte[36];
            transport.Execute(Inquiry36, data, ReadOnlySpan<byte>.Empty, Timeout10s).Ok.Should().BeTrue();
        }
        finally
        {
            transport.ReleaseExclusive();
        }
    }

    [SkippableFact]
    public void ReadCd_27Sectors_Succeeds()
    {
        using var transport = HwDrive.OpenOrSkip();
        var firstAudioLba = FindFirstAudioTrackLba(transport);
        Skip.If(firstAudioLba is null, "No audio CD in the drive.");

        var data = new byte[27 * 2352];
        var result = transport.Execute(ReadCdCdb(firstAudioLba!.Value, 27), data, ReadOnlySpan<byte>.Empty, TimeSpan.FromSeconds(30));

        result.Ok.Should().BeTrue($"sense {result.Sense}");
        result.BytesTransferred.Should().Be(63504);
    }

    [SkippableFact]
    public async Task ReadCd_OverMaxTransfer_ThrowsArgumentExceptionWithoutHang()
    {
        // Disposed in 'finally' unless the call hung: Dispose would then queue behind the stuck job and hang the run.
        var transport = HwDrive.OpenOrSkip();
        var hung = false;
        try
        {
            var sectors = (transport.MaxTransferBytes / 2352) + 1;
            var data = new byte[sectors * 2352];
            data.Length.Should().BeGreaterThan(transport.MaxTransferBytes);

            var lba = FindFirstAudioTrackLba(transport) ?? 0;
            var call = Task.Run<Exception?>(() =>
            {
                try
                {
                    transport.Execute(ReadCdCdb(lba, sectors), data, ReadOnlySpan<byte>.Empty, TimeSpan.FromSeconds(30));
                    return null;
                }
                catch (Exception ex) when (ex is ArgumentException or OpticalException)
                {
                    return ex;
                }
            });

            var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(60)));
            if (finished != call)
            {
                // Leak the transport on purpose (its worker is a background thread).
                hung = true;
                Assert.Fail("An oversize transfer must fail, not hang.");
            }

            var error = await call;
            error.Should().BeOfType<ArgumentException>("the transport rejects transfers above MaxTransferBytes up front");
        }
        finally
        {
            if (!hung)
            {
                transport.Dispose();
            }
        }
    }

    [SkippableFact]
    public void Exclusive_DoubleAcquireSingleRelease_LeavesNothingLocked()
    {
        Skip.If(IsElevated(), "Run from a non-elevated console.");
        var transport = (ImapiTransport)HwDrive.OpenOrSkip();
        try
        {
            transport.AcquireExclusive("MusicBurner.Tests");
            transport.AcquireExclusive("MusicBurner.Tests");
            transport.ExclusiveAccessOwner.Should().NotBeNullOrEmpty();

            transport.ReleaseExclusive();
            transport.ExclusiveAccessOwner.Should().BeNullOrEmpty();

            var second = () => transport.ReleaseExclusive();
            second.Should().NotThrow();
        }
        finally
        {
            transport.Dispose();
        }

        var dispose = () => transport.Dispose();
        dispose.Should().NotThrow();
        var release = () => transport.ReleaseExclusive();
        release.Should().NotThrow("ReleaseExclusive is idempotent, also after Dispose");

        // Another transport sees no owner and can take the drive.
        using var other = (ImapiTransport)HwDrive.OpenOrSkip();
        other.ExclusiveAccessOwner.Should().BeNullOrEmpty();
        other.AcquireExclusive("MusicBurner.Tests.Other");
        other.ReleaseExclusive();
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

    private static readonly byte[] Inquiry36 = [0x12, 0x00, 0x00, 0x00, 0x24, 0x00];

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>READ CD (BEh): expected sector type any, user data only (byte 9 = 10h).</summary>
    private static byte[] ReadCdCdb(int lba, int sectors) =>
    [
        0xBE, 0x00,
        (byte)(lba >> 24), (byte)(lba >> 16), (byte)(lba >> 8), (byte)lba,
        (byte)(sectors >> 16), (byte)(sectors >> 8), (byte)sectors,
        0x10, 0x00, 0x00,
    ];

    /// <summary>LBA of the first audio track from READ TOC format 0, or null when there is no audio track.</summary>
    private static int? FindFirstAudioTrackLba(IMmcTransport transport)
    {
        byte[] cdb = [0x43, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00];
        var toc = new byte[0x800];
        var result = transport.Execute(cdb, toc, ReadOnlySpan<byte>.Empty, Timeout10s);
        if (!result.Ok || result.BytesTransferred < 12)
        {
            return null;
        }

        var length = Math.Min(result.BytesTransferred, ((toc[0] << 8) | toc[1]) + 2);
        for (var offset = 4; offset + 8 <= length; offset += 8)
        {
            var control = toc[offset + 1] & 0x0F;
            var track = toc[offset + 2];
            if (track != 0xAA && (control & 0x04) == 0)
            {
                return (toc[offset + 4] << 24) | (toc[offset + 5] << 16) | (toc[offset + 6] << 8) | toc[offset + 7];
            }
        }

        return null;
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
