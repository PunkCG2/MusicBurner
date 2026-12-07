using MusicBurner.Core.Metadata;

namespace MusicBurner.Core.Tests.Metadata;

public class DiscIdTests
{
    // Worked example from https://musicbrainz.org/doc/Disc_ID_Calculation (checked 2026-12-07):
    // first 1, last 6, lead-out 95462, offsets 150 15363 32314 46592 63414 80489 (all with the
    // 150-sector lead-in already added). Our API takes LBAs, so 150 is subtracted here.
    private const int First = 1;
    private const int Last = 6;
    private const long LeadOutLba = 95462 - 150;
    private static readonly long[] StartLbas = [150 - 150, 15363 - 150, 32314 - 150, 46592 - 150, 63414 - 150, 80489 - 150];

    [Fact]
    public void Matches_musicbrainz_documentation_example()
    {
        DiscId.Compute(First, Last, LeadOutLba, StartLbas).Should().Be("49HHV7Eb8UKF3aQiNmu1GR8vKTY-");
    }

    [Fact]
    public void TocQuery_format()
    {
        DiscId.TocQuery(First, Last, LeadOutLba, StartLbas).Should().Be("1+6+95462+150+15363+32314+46592+63414+80489");
    }

    [Fact]
    public void Id_is_28_characters_with_musicbrainz_alphabet()
    {
        var id = DiscId.Compute(First, Last, LeadOutLba, StartLbas);
        id.Should().HaveLength(28);
        id.Should().NotContainAny("+", "/", "=");
    }

    [Fact]
    public void Rejects_track_count_mismatch()
    {
        var act = () => DiscId.Compute(1, 6, LeadOutLba, [0, 100]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Rejects_out_of_range_track_numbers()
    {
        var act = () => DiscId.Compute(0, 1, LeadOutLba, [0, 100]);
        act.Should().Throw<ArgumentOutOfRangeException>();
        var act2 = () => DiscId.TocQuery(3, 2, LeadOutLba, []);
        act2.Should().Throw<ArgumentOutOfRangeException>();
    }
}
