using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

/// <summary>Replays the real GU90N captures (tests/fixtures/gu90n) when they are present in the tree.</summary>
public class RealFixtureTests
{
    /// <summary>tests/fixtures/gu90n/&lt;set&gt; found by walking up from the test binaries, or null.</summary>
    internal static string? FixtureDir(string set)
    {
        // Override for running against captures outside the tree (e.g. another worktree).
        var root = Environment.GetEnvironmentVariable("MUSICBURNER_GU90N_DIR");
        if (!string.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, set)))
        {
            return Path.Combine(root, set);
        }

        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "tests", "fixtures", "gu90n", set);
            if (Directory.Exists(candidate) && Directory.GetFiles(candidate, "*.json").Length > 0)
            {
                return candidate;
            }
        }

        return null;
    }

    [SkippableFact]
    public void Gu90n_BlankCdr_ReplaysThroughMediaInfoProvider()
    {
        var dir = FixtureDir("blank-cdr");
        Skip.If(dir is null, "gu90n fixtures not present yet");

        var info = new MediaInfoProvider().Query(FakeTransport.FromDirectory(dir!));

        info.Kind.Should().Be(MediaKind.CdR);
        info.State.Should().Be(MediaState.Blank);
        info.CdTextCapable.Should().BeTrue();
        info.TestWriteCapable.Should().BeTrue();
        info.BufeCapable.Should().BeTrue();
        info.LastLeadOutLba.Should().BeInRange(359_843 - 1000, 359_843 + 1000);
        info.LeadInStartLba.Should().BeNegative();
        info.WriteSpeedsX.Should().Equal(24, 16, 10);
    }
}
