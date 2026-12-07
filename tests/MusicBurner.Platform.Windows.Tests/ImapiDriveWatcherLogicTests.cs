using MusicBurner.Optical;

namespace MusicBurner.Platform.Windows.Tests;

/// <summary>Hardware-free tests of the poll comparison in <see cref="ImapiDriveWatcher"/>.</summary>
public class ImapiDriveWatcherLogicTests
{
    private static readonly DriveId Gu90n = new("\\\\?\\usbstor#cdrom&ven_hl-dt-st", "HL-DT-ST DVD+-RW GU90N (F:\\)");

    [Fact]
    public void SameIds_SameDrive_IsTrue() =>
        Assert.True(ImapiDriveWatcher.SameIds([Gu90n], [Gu90n.Id]));

    [Fact]
    public void SameIds_DrivePluggedIn_IsFalse() =>
        Assert.False(ImapiDriveWatcher.SameIds([], [Gu90n.Id]));

    [Fact]
    public void SameIds_DriveUnplugged_IsFalse() =>
        Assert.False(ImapiDriveWatcher.SameIds([Gu90n], []));

    [Fact]
    public void SameIds_DifferentDrive_IsFalse() =>
        Assert.False(ImapiDriveWatcher.SameIds([Gu90n], ["\\\\?\\ide#cdromother"]));

    [Fact]
    public void SameIds_OrderIgnored_IsTrue()
    {
        var other = new DriveId("b", "Other (G:\\)");
        Assert.True(ImapiDriveWatcher.SameIds([Gu90n, other], ["b", Gu90n.Id]));
    }
}
