using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Verify;

public class MediaRefresherTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static bool IsToc0(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 0;

    private static RefreshResult Refresh(FakeTransport t, List<TimeSpan> delays)
    {
        var clock = TimeSpan.Zero;
        return MediaRefresher.Refresh(new MmcDevice(t), Timeout, d => { delays.Add(d); clock += d; }, () => clock,
                                      CancellationToken.None);
    }

    [Fact]
    public void Refresh_TocAppearsAfterRetries_TocReady()
    {
        var t = new FakeTransport();
        t.On(IsToc0, _ => FakeResponse.Data(VerifyDrive.Toc(VerifyDrive.ThreeTracks())));
        t.Once(IsToc0, FakeResponse.Check(5, 0x24, 0)); // still "blank"
        t.Once(c => c[0] == 0x00, FakeResponse.Check(2, 0x04, 0x01)); // becoming ready
        t.Once(c => c[0] == 0x00, FakeResponse.Check(6, 0x28, 0x00)); // medium may have changed
        t.AcquireExclusive("test");
        var delays = new List<TimeSpan>();

        var r = Refresh(t, delays);

        r.Should().Be(RefreshResult.TocReady);
        delays.Should().HaveCount(3);
        t.Events.Should().ContainInOrder("acquire", "release", "cmd 00");
        t.ExclusiveHeld.Should().BeFalse();
        t.Opcodes.Should().NotContain(0x1B, "the refresher never ejects");
    }

    [Fact]
    public void Refresh_StillBlankAfterTimeout_NeedsReload()
    {
        var t = new FakeTransport();
        t.On(IsToc0, _ => FakeResponse.Check(5, 0x24, 0));
        var delays = new List<TimeSpan>();

        var r = Refresh(t, delays);

        r.Should().Be(RefreshResult.NeedsReload);
        delays.Aggregate(TimeSpan.Zero, (a, b) => a + b).Should().BeGreaterThanOrEqualTo(Timeout);
        t.CallsOf(0x43).Count.Should().BeGreaterThan(1);
        t.Opcodes.Should().NotContain(0x1B, "the caller ejects and prompts the user");
    }

    [Fact]
    public void Refresh_EmptyTocWithoutTracks_KeepsWaiting()
    {
        var t = new FakeTransport();
        t.On(IsToc0, _ => FakeResponse.Data([0, 2, 1, 0]));

        Refresh(t, []).Should().Be(RefreshResult.NeedsReload);
    }

    [Fact]
    public void Refresh_NoMedium_NeedsReloadWithoutWaitingTheFullTimeout()
    {
        // GU90N: the disc was ejected right after the burn; TEST UNIT READY says 02/3A/02 (tray open).
        var t = new FakeTransport();
        t.On(c => c[0] == 0x00, _ => FakeResponse.Check(2, 0x3A, 0x02));
        var delays = new List<TimeSpan>();

        var r = Refresh(t, delays);

        r.Should().Be(RefreshResult.NeedsReload);
        delays.Count.Should().BeLessThan(MediaRefresher.NoMediumAttempts);
        t.CallsOf(0x00).Should().HaveCount(MediaRefresher.NoMediumAttempts);
    }

    [Fact]
    public void Refresh_NoMediumBriefly_KeepsWaitingForTheToc()
    {
        var t = new FakeTransport();
        t.On(IsToc0, _ => FakeResponse.Data(VerifyDrive.Toc(VerifyDrive.ThreeTracks())));
        t.Once(c => c[0] == 0x00, FakeResponse.Check(2, 0x3A, 0x00));

        Refresh(t, []).Should().Be(RefreshResult.TocReady);
    }
}
