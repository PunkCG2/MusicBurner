using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

public class ReadyWaiterTests
{
    private readonly List<TimeSpan> _delays = [];

    private ReadyState Wait(FakeTransport t) => ReadyWaiter.Wait(new MmcDevice(t), _delays.Add);

    [Fact]
    public void Ready_ReturnsImmediately()
    {
        Wait(new FakeTransport()).Should().Be(ReadyState.Ready);
        _delays.Should().BeEmpty();
    }

    [Theory]
    [InlineData(2, 0x04, 0x01)] // NOT READY, becoming ready
    [InlineData(2, 0x04, 0x07)] // NOT READY, operation in progress
    [InlineData(6, 0x28, 0x00)] // UNIT ATTENTION, medium may have changed
    [InlineData(6, 0x29, 0x00)] // UNIT ATTENTION, reset
    public void Transient_RetriedWithDelay(byte key, byte asc, byte ascq)
    {
        var t = new FakeTransport();
        t.Once(c => c[0] == 0, FakeResponse.Check(key, asc, ascq));
        t.Once(c => c[0] == 0, FakeResponse.Check(key, asc, ascq));

        Wait(t).Should().Be(ReadyState.Ready);

        t.CallsOf(0x00).Should().HaveCount(3);
        _delays.Should().Equal(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public void BecomingReadyThenNoMedium_ReturnsNoMedium()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(2, 0x3A, 0x01));
        t.Once(c => c[0] == 0, FakeResponse.Check(2, 0x04, 0x01));

        Wait(t).Should().Be(ReadyState.NoMedium);
    }

    [Fact]
    public void PersistentNotReady_ThrowsAfterAbout20Seconds()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(2, 0x04, 0x01));

        var act = () => Wait(t);

        act.Should().Throw<OpticalException>().Which.Sense.Should().Be(new MmcSense(2, 0x04, 0x01));
        t.CallsOf(0x00).Should().HaveCount(ReadyWaiter.MaxAttempts);
        TimeSpan.FromTicks(_delays.Sum(d => d.Ticks)).Should().BeCloseTo(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void OtherError_ThrowsImmediately()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(4, 0x44, 0));

        var act = () => Wait(t);

        act.Should().Throw<OpticalException>();
        t.CallsOf(0x00).Should().ContainSingle();
    }

    [Fact]
    public void Cancelled_Throws()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(2, 0x04, 0x01));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => ReadyWaiter.Wait(new MmcDevice(t), _delays.Add, cts.Token);

        act.Should().Throw<OperationCanceledException>();
    }
}
