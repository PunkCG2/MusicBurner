using System.Buffers.Binary;
using MusicBurner.Optical.Play;

namespace MusicBurner.Optical.Tests.Play;

public class PlaybackPlanTests
{
    // Audio tracks at 0, 18000, 36000; lead-out 54000.
    private static readonly DiscToc ThreeTracks = DiscToc.Parse(Toc((1, 0, 0), (2, 0, 18000), (3, 0, 36000), (0xAA, 0, 54000)));

    // READ TOC format 0 reply from (track, control, LBA) descriptors (same builder as DiscTocTests).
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

    private static void ShouldBeOrderedWithoutOverlap(IReadOnlyList<PlaySegment> segments)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            segments[i].StartLba.Should().BeLessThan(segments[i].EndLba);
            if (i > 0)
            {
                segments[i].StartLba.Should().BeGreaterThanOrEqualTo(segments[i - 1].EndLba);
            }
        }
    }

    [Fact]
    public void Normal_is_one_segment_to_end_of_last_audio_track()
    {
        var plan = PlaybackPlan.Normal(ThreeTracks, 2);

        plan.Mode.Should().Be(PlayMode.Normal);
        plan.Segments.Should().Equal(new PlaySegment(18000, 54000));
    }

    [Fact]
    public void IntroScan_segments()
    {
        var plan = PlaybackPlan.IntroScan(ThreeTracks, 1, 10);

        plan.Mode.Should().Be(PlayMode.IntroScan);
        plan.Segments.Should().Equal(new PlaySegment(0, 750), new PlaySegment(18000, 18750), new PlaySegment(36000, 36750));
    }

    [Fact]
    public void IntroScan_from_track_2_starts_there()
    {
        var plan = PlaybackPlan.IntroScan(ThreeTracks, 2, 10);

        plan.Segments[0].Should().Be(new PlaySegment(18000, 18750));
        plan.Segments.Should().HaveCount(2);
    }

    [Fact]
    public void AcrossChanges_segments()
    {
        var plan = PlaybackPlan.AcrossChanges(ThreeTracks, 1, 5);

        plan.Mode.Should().Be(PlayMode.AcrossChanges);
        plan.Segments.Should().Equal(new PlaySegment(17625, 18375), new PlaySegment(35625, 36375));
    }

    [Fact]
    public void AcrossChanges_from_track_3_starts_at_change_into_3()
    {
        var plan = PlaybackPlan.AcrossChanges(ThreeTracks, 3, 5);

        plan.Segments[0].Should().Be(new PlaySegment(35625, 36375));
        plan.Segments.Should().HaveCount(1);
    }

    [Fact]
    public void Short_tracks_are_clipped_and_never_overlap()
    {
        var toc = DiscToc.Parse(Toc((1, 0, 0), (2, 0, 300), (3, 0, 600), (0xAA, 0, 900)));

        PlaybackPlan.IntroScan(toc, 1, 10).Segments
            .Should().Equal(new PlaySegment(0, 300), new PlaySegment(300, 600), new PlaySegment(600, 900));

        var across = PlaybackPlan.AcrossChanges(toc, 1, 5).Segments;
        across.Should().NotBeEmpty();
        across.Should().OnlyContain(s => s.StartLba >= 0 && s.EndLba <= 900);
        ShouldBeOrderedWithoutOverlap(across);
    }

    [Fact]
    public void CdExtra_plan_never_enters_session_gap()
    {
        var toc = DiscToc.Parse(Toc((1, 0, 0), (2, 0, 100000), (3, 4, 250000), (0xAA, 4, 300000)));
        var limit = 250000 - 11400;

        PlaybackPlan[] plans =
        [
            PlaybackPlan.Normal(toc, 1),
            PlaybackPlan.Normal(toc, 2),
            PlaybackPlan.IntroScan(toc, 1, 30),
            PlaybackPlan.AcrossChanges(toc, 1, 15),
        ];

        foreach (var plan in plans)
        {
            plan.Segments.Should().NotBeEmpty();
            plan.Segments.Should().OnlyContain(s => s.EndLba <= limit);
        }

        PlaybackPlan.Normal(toc, 1).NextStart(100000).Should().Be(-1);
    }

    [Fact]
    public void Previous_restarts_track_after_3s()
    {
        var plan = PlaybackPlan.Normal(ThreeTracks, 1);

        plan.PreviousStart(18000 + 225).Should().Be(18000);
        plan.PreviousStart(18000 + 224).Should().Be(0);
        plan.PreviousStart(100).Should().Be(0);
    }

    [Fact]
    public void Next_in_normal_is_next_audio_track()
    {
        var plan = PlaybackPlan.Normal(ThreeTracks, 1);

        plan.NextStart(0).Should().Be(18000);
        plan.NextStart(17999).Should().Be(18000);
        plan.NextStart(18000).Should().Be(36000);
    }

    [Fact]
    public void Next_at_last_track_is_minus_one()
    {
        PlaybackPlan.Normal(ThreeTracks, 1).NextStart(40000).Should().Be(-1);
    }

    [Fact]
    public void Next_and_previous_in_scans_move_by_segment()
    {
        var plan = PlaybackPlan.IntroScan(ThreeTracks, 1, 10);

        plan.NextStart(100).Should().Be(18000);
        plan.NextStart(18100).Should().Be(36000);
        plan.NextStart(36100).Should().Be(-1);
        plan.PreviousStart(36100).Should().Be(18000);
        plan.PreviousStart(18700).Should().Be(0);
        plan.PreviousStart(700).Should().Be(0);
    }

    [Fact]
    public void SegmentAt_finds_containing_segment()
    {
        var plan = PlaybackPlan.IntroScan(ThreeTracks, 1, 10);

        plan.SegmentAt(0).Should().Be(0);
        plan.SegmentAt(749).Should().Be(0);
        plan.SegmentAt(750).Should().Be(-1);
        plan.SegmentAt(18000).Should().Be(1);
        plan.SegmentAt(36749).Should().Be(2);
        plan.SegmentAt(54000).Should().Be(-1);
    }

    [Fact]
    public void Locate_counts_gap_as_previous_track()
    {
        var (track, inTrack, length) = PlaybackPlan.Locate(ThreeTracks, 17999);

        track.Should().Be(1);
        inTrack.Should().BeCloseTo(TimeSpan.FromSeconds(17999 / 75.0), TimeSpan.FromMilliseconds(1));
        length.Should().Be(TimeSpan.FromSeconds(240));
    }

    [Fact]
    public void Locate_second_track_starts_at_zero()
    {
        var (track, inTrack, _) = PlaybackPlan.Locate(ThreeTracks, 18000);

        track.Should().Be(2);
        inTrack.Should().Be(TimeSpan.Zero);
    }
}
