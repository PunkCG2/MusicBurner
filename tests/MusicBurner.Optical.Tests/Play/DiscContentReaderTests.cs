using System.Buffers.Binary;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Verify;

namespace MusicBurner.Optical.Tests.Play;

public class DiscContentReaderTests
{
    private static CdTextBlock Text()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        foreach (var title in new[] { "Uno", "Dos" })
        {
            var t = new TrackItem { SourcePath = title + ".flac" };
            t.Own[CdTextField.Title] = title;
            p.Tracks.Add(t);
        }

        return CdTextEncoder.Encode(p, new CdTextOptions());
    }

    private static byte[] Format5(ReadOnlySpan<byte> packs)
    {
        var r = new byte[4 + packs.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        packs.CopyTo(r.AsSpan(4));
        return r;
    }

    private static bool IsCdTextRead(byte[] c) => c[0] == 0x43 && (c[2] & 0x0F) == 5;

    private static int CdTextReads(FakeTransport t) => t.Calls.Count(c => IsCdTextRead(c.Cdb));

    [Fact]
    public void ReadToc_parses_format_0_track_1()
    {
        var t = new FakeTransport();
        t.On(c => c[0] == 0x43 && (c[2] & 0x0F) == 0 && c[6] == 1, _ => FakeResponse.Data(SyntheticDrive.Toc(300000)));

        var toc = DiscContentReader.ReadToc(new MmcDevice(t));

        toc.AudioTracks.Select(x => x.Number).Should().Equal(1, 2);
        toc.LeadOutLba.Should().Be(300000);
    }

    [Fact]
    public void ReadCdText_merges_and_decodes()
    {
        var packs = Text().Packs.ToArray();
        var t = new FakeTransport();
        t.On(c => IsCdTextRead(c), _ => FakeResponse.Data(Format5(packs)));

        var text = DiscContentReader.ReadCdText(new MmcDevice(t));

        text[(CdTextField.Title, 1)].Should().Be("Uno");
        text[(CdTextField.Title, 2)].Should().Be("Dos");
        text[(CdTextField.Title, 0)].Should().Be("Noches de ruta");
        // The second read adds no new sequence numbers: reads stop there.
        CdTextReads(t).Should().Be(2);
        t.Calls.Where(c => IsCdTextRead(c.Cdb)).Should().OnlyContain(c => c.Timeout == DiscVerifier.CdTextReadTimeout);
    }

    [Fact]
    public void ReadCdText_recovers_packs_from_later_reads()
    {
        var packs = Text().Packs.ToArray();
        var broken = packs.ToArray();
        broken[CdTextEncoder.PackSize + 5] ^= 0xFF; // bad CRC on the second pack (a track title)
        var t = new FakeTransport();
        t.On(c => IsCdTextRead(c), _ => FakeResponse.Data(Format5(packs)));
        t.Once(c => IsCdTextRead(c), FakeResponse.Data(Format5(broken))); // later rules win: this one answers first

        var text = DiscContentReader.ReadCdText(new MmcDevice(t));

        text.Should().BeEquivalentTo(CdTextEncoder.Decode(packs));
        CdTextReads(t).Should().Be(3);
    }

    [Fact]
    public void ReadCdText_drive_error_returns_empty()
    {
        var t = new FakeTransport();
        t.On(c => IsCdTextRead(c), _ => FakeResponse.Check(5, 0x24, 0));

        DiscContentReader.ReadCdText(new MmcDevice(t)).Should().BeEmpty();
        CdTextReads(t).Should().Be(1);
    }

    [Fact]
    public void ReadCdText_empty_reply_returns_empty()
    {
        var t = new FakeTransport();
        t.On(c => IsCdTextRead(c), _ => FakeResponse.Data(Format5([])));

        DiscContentReader.ReadCdText(new MmcDevice(t)).Should().BeEmpty();
    }

    [Fact]
    public void ReadCdText_lost_disc_throws()
    {
        var t = new FakeTransport();
        t.On(c => IsCdTextRead(c), _ => FakeResponse.Check(2, 0x3A, 0));

        var act = () => DiscContentReader.ReadCdText(new MmcDevice(t));

        act.Should().Throw<MediumLostException>();
    }
}
