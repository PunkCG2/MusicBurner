using System.Buffers.Binary;
using MusicBurner.Optical.Play;

namespace MusicBurner.Optical.Tests.Play;

public class DiscTocTests
{
    // READ TOC format 0 reply (same layout as SyntheticDrive.Toc) from (track, control, LBA) descriptors.
    private static byte[] Toc(params (byte Track, byte Control, int Lba)[] entries)
    {
        var r = new byte[4 + 8 * entries.Length];
        BinaryPrimitives.WriteUInt16BigEndian(r, (ushort)(r.Length - 2));
        r[2] = entries[0].Track;
        r[3] = entries[^2].Track;
        for (var i = 0; i < entries.Length; i++)
        {
            var d = r.AsSpan(4 + 8 * i);
            d[1] = (byte)(0x10 | entries[i].Control);
            d[2] = entries[i].Track;
            BinaryPrimitives.WriteInt32BigEndian(d[4..], entries[i].Lba);
        }

        return r;
    }

    [Fact]
    public void Parse_two_audio_tracks()
    {
        var toc = DiscToc.Parse(SyntheticDrive.Toc(300000));

        toc.Tracks.Should().HaveCount(2);
        toc.AudioTracks.Should().HaveCount(2);
        toc.HasAudio.Should().BeTrue();
        toc.LeadOutLba.Should().Be(300000);
        toc.Tracks[0].Should().Be(new TocTrack(1, 0, true, 150000));
        toc.Tracks[1].Should().Be(new TocTrack(2, 150000, true, 300000));
    }

    [Fact]
    public void Parse_cd_extra_ends_last_audio_track_before_session_gap()
    {
        var toc = DiscToc.Parse(Toc((1, 0, 0), (2, 0, 100000), (3, 4, 250000), (0xAA, 4, 300000)));

        toc.AudioTracks.Should().HaveCount(2);
        toc.Tracks[0].EndLba.Should().Be(100000);
        toc.Tracks[1].EndLba.Should().Be(250000 - DiscToc.MixedModeGapSectors);
        toc.Tracks[1].EndLba.Should().Be(250000 - 11400);
        toc.Tracks[2].Should().Be(new TocTrack(3, 250000, false, 300000));
    }

    [Fact]
    public void Parse_data_only_has_no_audio()
    {
        var toc = DiscToc.Parse(SyntheticDrive.Toc(300000, data: true));

        toc.HasAudio.Should().BeFalse();
        toc.AudioTracks.Should().BeEmpty();
        toc.Tracks.Should().HaveCount(2);
    }

    [Fact]
    public void Parse_reply_without_lead_out_has_no_tracks()
    {
        var full = SyntheticDrive.Toc(300000);
        var truncated = full.AsSpan(0, 4 + 2 * 8).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(truncated, (ushort)(truncated.Length - 2));

        DiscToc.Parse(truncated).HasAudio.Should().BeFalse();
        DiscToc.Parse([]).Tracks.Should().BeEmpty();
    }
}
