using MusicBurner.App.Services;

namespace MusicBurner.App.Tests;

public sealed class DiagnosticLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mb-diag-" + Guid.NewGuid().ToString("N"));

    public DiagnosticLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Prune_DeletesLogsOlderThanSevenDays()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0);
        var old = Path.Combine(_dir, "diag-20261120.log");
        var recent = Path.Combine(_dir, "diag-20261201.log");
        var other = Path.Combine(_dir, "notes.txt");
        foreach (var f in new[] { old, recent, other }) File.WriteAllText(f, "x");
        File.SetLastWriteTime(old, now.AddDays(-8));
        File.SetLastWriteTime(recent, now.AddDays(-3));
        File.SetLastWriteTime(other, now.AddDays(-30));

        DiagnosticLog.Prune(_dir, now);

        File.Exists(old).Should().BeFalse();
        File.Exists(recent).Should().BeTrue();
        File.Exists(other).Should().BeTrue("only diag-*.log files are pruned");
    }

    [Fact]
    public void RollingWriter_TwoWritersOnTheSameFolder_BothWrite()
    {
        // A second instance with --diag: before, its open failed (sharing violation) and every Trace call threw.
        var now = new DateTime(2026, 12, 7, 10, 0, 0);
        using var first = new RollingLogWriter(_dir, () => now, maxBytes: 1_000_000);
        using var second = new RollingLogWriter(_dir, () => now, maxBytes: 1_000_000);

        first.Write("one ");
        second.Write("two ");
        first.Flush();

        var text = string.Concat(Directory.GetFiles(_dir, "diag-*.log").Select(f =>
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamReader(s).ReadToEnd();
        }));
        text.Should().Contain("one").And.Contain("two");
    }

    [Fact]
    public void RollingWriter_FolderGone_DropsTheLineInsteadOfThrowing_ThenRecovers()
    {
        var now = new DateTime(2026, 12, 7, 10, 0, 0);
        var dir = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(dir);
        using var w = new RollingLogWriter(dir, () => now, maxBytes: 1_000_000);
        w.Write("first ");
        w.Dispose();
        using var w2 = new RollingLogWriter(dir, () => now, maxBytes: 1_000_000);
        Directory.Delete(dir, recursive: true);

        var write = () => w2.Write("lost ");
        write.Should().NotThrow("a log write must never throw into the app");

        Directory.CreateDirectory(dir);
        w2.Write("back ");
        w2.Flush();
        using var s = new FileStream(Path.Combine(dir, "diag-20261207.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        new StreamReader(s).ReadToEnd().Should().Contain("back");
    }

    [Fact]
    public void RollingWriter_StartsNextFileAtSizeCap()
    {
        var now = new DateTime(2026, 12, 4, 10, 0, 0);
        using (var w = new RollingLogWriter(_dir, () => now, maxBytes: 100))
        {
            w.Write(new string('a', 60));
            w.Write(new string('b', 60));
            w.Write(new string('c', 30));
            w.CurrentPath.Should().EndWith("diag-20261204-2.log");
        }

        File.ReadAllText(Path.Combine(_dir, "diag-20261204.log")).Should().Be(new string('a', 60));
        File.ReadAllText(Path.Combine(_dir, "diag-20261204-2.log")).Should().Be(new string('b', 60) + new string('c', 30));
        Directory.GetFiles(_dir).Should().OnlyContain(f => new FileInfo(f).Length <= 100);
    }

    [Fact]
    public void RollingWriter_NewDay_NewFile_AndAppendsToExistingFileBelowCap()
    {
        var now = new DateTime(2026, 12, 4, 23, 59, 0);
        File.WriteAllText(Path.Combine(_dir, "diag-20261204.log"), "earlier|");
        using (var w = new RollingLogWriter(_dir, () => now, maxBytes: 1000))
        {
            w.Write("one|");
            now = now.AddMinutes(2);
            w.Write("two|");
        }

        File.ReadAllText(Path.Combine(_dir, "diag-20261204.log")).Should().Be("earlier|one|");
        File.ReadAllText(Path.Combine(_dir, "diag-20261205.log")).Should().Be("two|");
    }

    [Fact]
    public void Help_WarnsThatTheLogMayContainFilePaths()
    {
        DiagnosticLog.Help.Should().Contain("--diag").And.Contain("file paths").And.Contain("7 days").And.Contain("5 MB");
        DiagnosticLog.MaxFileBytes.Should().Be(5 * 1024 * 1024);
        DiagnosticLog.KeepDays.Should().Be(7);
    }
}
