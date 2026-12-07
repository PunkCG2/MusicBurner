using MusicBurner.Optical;

namespace MusicBurner.Platform.Windows.Tests;

/// <summary>Tests of <see cref="CdromArrivalNotifier"/> and the drive-letter wait of <see cref="ImapiDriveWatcher"/>.</summary>
public class CdromArrivalNotifierTests
{
    [Fact]
    public void BuildFilter_DeviceInterfaceOfCdromClass()
    {
        var f = CdromArrivalNotifier.BuildFilter(CdromArrivalNotifier.CdromInterfaceClass);

        Assert.Equal(416, f.Length);
        Assert.Equal(416, BitConverter.ToInt32(f, 0)); // cbSize
        Assert.Equal(0, BitConverter.ToInt32(f, 4)); // Flags
        Assert.Equal(0, BitConverter.ToInt32(f, 8)); // CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE
        Assert.Equal(new Guid("53F56308-B6BF-11D0-94F2-00A0C91EFB8B"), new Guid(f.AsSpan(16, 16)));
    }

    [Fact]
    public void Register_ThenDispose_NoDeviceNeeded()
    {
        using var n = new CdromArrivalNotifier(_ => { });
        n.Dispose(); // Twice through using: must be idempotent.
    }

    [Fact]
    public void LacksLetter_DriveWithoutVolumePath_IsTrue() =>
        Assert.True(ImapiDriveWatcher.LacksLetter([new DriveId("a", "HL-DT-ST DVD+-RW GU90N")]));

    [Fact]
    public void LacksLetter_AllDrivesHaveLetters_IsFalse() =>
        Assert.False(ImapiDriveWatcher.LacksLetter([new DriveId("a", "HL-DT-ST DVD+-RW GU90N (F:\\)")]));

    [Fact]
    public void LacksLetter_NoDrives_IsFalse() =>
        Assert.False(ImapiDriveWatcher.LacksLetter([]));

    private static readonly DriveId WithLetter = new(@"\\?\USBSTOR#CDROM&VEN_X#1", "HL-DT-ST DVD+-RW GU90N (F:\\)");

    [Fact]
    public void Settled_ArrivalNotYetListedByImapi_IsFalse() =>
        Assert.False(ImapiDriveWatcher.Settled(now: [], present: [WithLetter.Id]));

    [Fact]
    public void Settled_ArrivalListedWithoutLetter_IsFalse() =>
        Assert.False(ImapiDriveWatcher.Settled(now: [WithLetter with { DisplayName = "HL-DT-ST DVD+-RW GU90N" }], present: [WithLetter.Id]));

    [Fact]
    public void Settled_ArrivalListedWithLetter_CaseIgnored_IsTrue() =>
        Assert.True(ImapiDriveWatcher.Settled(now: [WithLetter], present: [WithLetter.Id.ToLowerInvariant()]));

    [Fact]
    public void Settled_RemovalNotYetListedByImapi_IsFalse() =>
        Assert.False(ImapiDriveWatcher.Settled(now: [WithLetter], present: []));

    [Fact]
    public void Settled_RemovalListed_IsTrue() =>
        Assert.True(ImapiDriveWatcher.Settled(now: [], present: []));

    [Fact]
    public void Settled_WindowsListUnreadable_LettersDecide() =>
        Assert.True(ImapiDriveWatcher.Settled(now: [WithLetter], present: null));

    [Fact]
    public void ParseMultiSz_TwoStrings() =>
        Assert.Equal(["a", "bc"], CdromArrivalNotifier.ParseMultiSz("a\0bc\0\0"));

    [Fact]
    public void ParseMultiSz_EmptyList() =>
        Assert.Empty(CdromArrivalNotifier.ParseMultiSz("\0"));

    [Fact]
    public void PresentInterfaces_Readable() =>
        Assert.NotNull(CdromArrivalNotifier.PresentInterfaces());
}
