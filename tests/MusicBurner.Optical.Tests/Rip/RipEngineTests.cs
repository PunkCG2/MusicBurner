using System.Text;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Rip;

public class RipEngineTests
{
    private static bool IsTocRead(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 0;

    private static byte[] Inquiry()
    {
        var inq = new byte[96];
        Encoding.ASCII.GetBytes("HL-DT-ST").CopyTo(inq, 8);
        Encoding.ASCII.GetBytes("DVDRAM GU90N    ").CopyTo(inq, 16);
        Encoding.ASCII.GetBytes("1.00").CopyTo(inq, 32);
        return inq;
    }

    private static RipEngine Engine(FakeTransport t) => new(() => t, new NoEncoders(), new NoTagger());

    [Fact]
    public async Task Load_reads_toc_and_identity()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Data(SyntheticDrive.Toc(300000)));
        t.On(0x12, Inquiry());

        var info = await Engine(t).LoadAsync(CancellationToken.None);

        info.Toc.AudioTracks.Select(x => x.Number).Should().Equal(1, 2);
        info.Drive.Should().Be("HL-DT-ST DVDRAM GU90N");
        info.Firmware.Should().Be("1.00");
        info.DriveKey.Should().Be("HL-DT-ST|DVDRAM GU90N");
        t.Events.Should().Contain("dispose");
        t.ExclusiveHeld.Should().BeFalse();
    }

    [Fact]
    public async Task Load_without_disc_throws_medium_lost()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Check(2, 0x3A, 0));

        var act = () => Engine(t).LoadAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<MediumLostException>()).Which.Code.Should().Be(MediumLostException.NoMedium);
    }

    [Fact]
    public async Task Load_retries_after_unit_attention()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Data(SyntheticDrive.Toc(300000)));
        t.Once(IsTocRead, FakeResponse.Check(6, 0x28, 0));

        var info = await Engine(t).LoadAsync(CancellationToken.None);

        info.Toc.AudioTracks.Should().HaveCount(2);
        t.Calls.Count(c => IsTocRead(c.Cdb)).Should().Be(2);
    }

    [Fact]
    public async Task Persistent_unit_attention_is_an_error_not_an_empty_toc()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Check(6, 0x29, 0));

        var act = () => Engine(t).LoadAsync(CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<OpticalException>()).Which;
        ex.Should().NotBeOfType<MediumLostException>();
        ex.Sense.Should().Be(new MmcSense(6, 0x29, 0));
        t.Calls.Count(c => IsTocRead(c.Cdb)).Should().Be(3);
    }

    [Fact]
    public async Task Other_drive_error_is_not_an_empty_toc()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Check(3, 0x02, 0));

        var act = () => Engine(t).LoadAsync(CancellationToken.None);

        await act.Should().ThrowAsync<OpticalException>();
    }

    [Fact]
    public async Task No_toc_gives_an_empty_toc()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Check(5, 0x24, 0));

        var info = await Engine(t).LoadAsync(CancellationToken.None);

        info.Toc.Tracks.Should().BeEmpty();
    }

    [Fact]
    public async Task Inquiry_failure_gives_empty_identity()
    {
        var t = new FakeTransport();
        t.On(IsTocRead, _ => FakeResponse.Data(SyntheticDrive.Toc(300000)));
        t.On(0x12, FakeResponse.Check(5, 0x20, 0));

        var info = await Engine(t).LoadAsync(CancellationToken.None);

        info.Toc.AudioTracks.Should().HaveCount(2);
        info.Drive.Should().BeEmpty();
        info.Firmware.Should().BeEmpty();
        info.DriveKey.Should().BeEmpty();
    }

    [Fact]
    public async Task Eject_refused_is_not_an_error()
    {
        var t = new FakeTransport();
        t.On(0x1B, FakeResponse.Check(5, 0x53, 0x02));

        await Engine(t).EjectAsync();

        t.CallsOf(0x1B).Should().ContainSingle();
        t.Events.Should().Contain("dispose");
    }

    [Fact]
    public async Task Rip_with_unopenable_drive_fails_with_a_log()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mb-rip-engine-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = Path.Combine(dir, "logs", "rip.log");
            var job = new RipJob(new DiscToc([], 0), [], new EncodeSettings(RipFormat.Flac), 0, log,
                                 new RipLogHeader("1", "", "", "", "", null, dir));
            var engine = new RipEngine(() => throw new InvalidOperationException("no drive"), new NoEncoders(),
                                       new NoTagger());

            var result = await engine.RipAsync(job, null, CancellationToken.None);

            result.Outcome.Should().Be(RipOutcome.Failed);
            result.Error.Should().Contain("no drive");
            File.ReadAllText(log).Should().Contain("no drive");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void Drive_key_and_names_come_from_inquiry()
    {
        var id = DriveIdentity.Parse(Inquiry())!;

        id.Name.Should().Be("HL-DT-ST DVDRAM GU90N");
        id.Revision.Should().Be("1.00");
        id.ModelKey.Should().Be("HL-DT-ST|DVDRAM GU90N");
        id.FullKey.Should().Be("HL-DT-ST|DVDRAM GU90N|1.00");
        new DriveIdentity("", "", "1.00").ModelKey.Should().BeEmpty("no model to key the offset by");
        new DriveIdentity("", "GU90N", "").Name.Should().Be("GU90N");
    }

    private sealed class NoEncoders : IAudioEncoderFactory
    {
        public IAudioEncoder Create(string path, EncodeSettings settings) => throw new NotSupportedException();
    }

    private sealed class NoTagger : IRipTagger
    {
        public void Write(string path, RipTags tags) => throw new NotSupportedException();
    }
}
