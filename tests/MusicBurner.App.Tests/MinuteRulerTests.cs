using MusicBurner.App.Controls;

namespace MusicBurner.App.Tests;

public sealed class MinuteRulerTests
{
    [Fact]
    public void Ruler_80min_MinorEvery5_LabelEvery10_FinalTick79()
    {
        var cap = 359_843 / 75.0 / 60.0; // 79.95 min

        var ticks = MinuteRuler.Ticks(cap);
        var regular = ticks.Take(ticks.Count - 1).ToList();

        regular.Select(t => t.Minute).Should().Equal(0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75);
        regular.Where(t => t.Major).Select(t => t.Minute).Should().Equal(0, 10, 20, 30, 40, 50, 60, 70);
        regular.Where(t => t.Label is not null).Select(t => t.Label).Should()
               .Equal("0", "10", "20", "30", "40", "50", "60", "70");
        regular.Where(t => !t.Major).Should().OnlyContain(t => t.Label == null);

        var final = ticks[^1];
        final.Minute.Should().BeApproximately(cap, 1e-9);
        final.Major.Should().BeTrue();
        final.Label.Should().Be("79 min");
    }

    [Fact]
    public void Ruler_MiniCd24_LabelEvery4()
    {
        var ticks = MinuteRuler.Ticks(24);
        var regular = ticks.Take(ticks.Count - 1).ToList();

        regular.Select(t => t.Minute).Should().Equal(Enumerable.Range(0, 24).Select(i => (double)i));
        regular.Where(t => t.Major).Select(t => t.Minute).Should().Equal(0, 4, 8, 12, 16, 20);
        regular.Where(t => t.Label is not null).Select(t => t.Label).Should().Equal("0", "4", "8", "12", "16");
        ticks[^1].Label.Should().Be("24 min");
    }

    [Theory]
    [InlineData(73.0, "60")]  // 70 is 3 min from the final mark: hidden
    [InlineData(74.0, "60")]  // exactly 4 min: hidden
    [InlineData(74.5, "70")]  // 4.5 min: shown
    public void Ruler_LastRegularLabelHiddenIfWithin4MinOfFinal(double cap, string lastLabel)
    {
        var ticks = MinuteRuler.Ticks(cap);

        ticks.Take(ticks.Count - 1).Last(t => t.Label is not null).Label.Should().Be(lastLabel);
        ticks.Should().Contain(t => t.Minute == 70 && t.Major, "the major mark itself stays");
        ticks[^1].Label.Should().Be($"{(int)cap} min");
    }

    [Fact]
    public void Ruler_NoCapacity_NoTicks() => MinuteRuler.Ticks(0).Should().BeEmpty();
}
