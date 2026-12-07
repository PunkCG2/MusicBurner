using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.Optical;

namespace MusicBurner.App.Tests;

/// <summary>The 2-second medium check keeps one transport open, and lets go of it whenever someone else may need the drive.</summary>
public class DriveMonitorTransportTests
{
    private readonly CountingWatcher _watcher = new();
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);

    private DriveMonitor Monitor() =>
        new(new DriveMediaSource(_watcher, new BlankProvider()), _settings);

    [Fact]
    public async Task Checks_reuse_one_transport()
    {
        using var monitor = Monitor();
        await monitor.PollOnceAsync(); // first poll: full query (its own transport)
        var afterQuery = _watcher.Opened.Count;

        for (var i = 0; i < 5; i++) await monitor.PollOnceAsync();

        _watcher.Opened.Count.Should().Be(afterQuery + 1, "five checks, one transport");
        _watcher.Opened[^1].Disposed.Should().BeFalse();
        _watcher.Opened[^1].Commands.Count(c => c == 0x00).Should().Be(5, "one TEST UNIT READY per check");
    }

    [Fact]
    public async Task Suspend_closes_the_check_transport()
    {
        using var monitor = Monitor();
        await monitor.PollOnceAsync();
        await monitor.PollOnceAsync();
        var check = _watcher.Opened[^1];

        using (await monitor.SuspendAsync())
        {
            check.Disposed.Should().BeTrue("a burn, rip or playback gets the drive with no monitor handle on it");
        }

        await monitor.PollOnceAsync();
        _watcher.Opened[^1].Should().NotBeSameAs(check, "checking again opens a fresh transport");
    }

    [Fact]
    public async Task Drive_list_change_closes_the_check_transport_before_the_next_check()
    {
        using var monitor = Monitor();
        await monitor.PollOnceAsync();
        await monitor.PollOnceAsync();
        var check = _watcher.Opened[^1];

        _watcher.RaiseDrivesChanged();
        await monitor.PollOnceAsync();

        check.Disposed.Should().BeTrue("an unplugged drive must not stay open");
    }

    [Fact]
    public async Task Failed_check_closes_the_transport()
    {
        using var monitor = Monitor();
        await monitor.PollOnceAsync();
        await monitor.PollOnceAsync();
        var check = _watcher.Opened[^1];

        check.Throw = true;
        await monitor.PollOnceAsync();

        check.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task Dispose_closes_the_check_transport()
    {
        var monitor = Monitor();
        await monitor.PollOnceAsync();
        await monitor.PollOnceAsync();
        var check = _watcher.Opened[^1];

        monitor.Dispose();

        check.Disposed.Should().BeTrue();
    }

    private sealed class BlankProvider : IMediaInfoProvider
    {
        public MediaInfo Query(IMmcTransport t) => FakeMediaInfo.BlankCdR80;
    }

    private sealed class CountingWatcher : IDriveWatcher
    {
        public List<CheckDrive> Opened { get; } = [];

        public IReadOnlyList<DriveId> Drives { get; } = [new DriveId("d", "GU90N (F:\\)")];

        public event EventHandler? DrivesChanged;

        public void RaiseDrivesChanged() => DrivesChanged?.Invoke(this, EventArgs.Empty);

        public IMmcTransport Open(DriveId id)
        {
            var t = new CheckDrive();
            Opened.Add(t);
            return t;
        }
    }

    /// <summary>A loaded drive with no media event; <see cref="Throw"/> makes every command fail at the transport.</summary>
    private sealed class CheckDrive : IMmcTransport
    {
        public List<byte> Commands { get; } = [];

        public bool Disposed { get; private set; }

        public bool Throw { get; set; }

        public int MaxTransferBytes => 65536;

        public void AcquireExclusive(string appName)
        {
        }

        public void ReleaseExclusive()
        {
        }

        public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            if (Throw) throw new InvalidOperationException("drive gone");
            Commands.Add(cdb[0]);
            if (cdb[0] == 0x4A)
            {
                byte[] e = [0, 6, 0x04, 0x10, 0, 0x02, 0, 0];
                e.CopyTo(dataIn);
                return new MmcResult(true, default, e.Length);
            }

            return new MmcResult(true, default, 0);
        }

        public void Dispose() => Disposed = true;
    }
}
