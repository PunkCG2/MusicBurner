using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.CdText;

public class CdTextUsageTests
{
    /// <summary>99 tracks with distinct 40-char titles and performers: far above 253 text packs.</summary>
    internal static BurnProject OverfullProject()
    {
        var p = new BurnProject();
        for (int i = 1; i <= 99; i++)
        {
            var t = new TrackItem { SourcePath = $"{i}.flac" };
            t.Own[CdTextField.Title] = $"Titulo largo numero {i:D2} de la pista xx";
            t.Own[CdTextField.Performer] = $"Interprete distinto numero {i:D2} aqui x";
            p.Tracks.Add(t);
        }

        return p;
    }

    [Fact]
    public void Usage_Over253Packs_ReturnsOver100()
    {
        CdTextUsage.Percent(OverfullProject(), new CdTextOptions()).Should().BeGreaterThan(100.0);
    }

    [Fact]
    public void Usage_LibburnExample_Is19Of253()
    {
        // NIGHTCATS: 22 packs = 19 text packs + 3 SIZE_INFO.
        CdTextUsage.Percent(CdTextTestData.NightcatsProject(), new CdTextOptions(0x09))
            .Should().BeApproximately(19 * 100.0 / 253, 1e-9);
    }

    [Fact]
    public void Usage_NoText_IsZero()
    {
        var p = new BurnProject();
        p.Tracks.Add(new TrackItem { SourcePath = "a.flac" });

        CdTextUsage.Percent(p, new CdTextOptions()).Should().Be(0);
    }
}
