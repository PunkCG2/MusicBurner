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
