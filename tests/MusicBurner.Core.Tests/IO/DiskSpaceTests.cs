using MusicBurner.Core.IO;

namespace MusicBurner.Core.Tests.IO;

public sealed class DiskSpaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mb-io-" + Guid.NewGuid().ToString("N"));

    public DiskSpaceTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void AvailableBytes_LocalFolder_IsPositive() =>
        DiskSpace.AvailableBytes(_dir).Should().BePositive();

    [SkippableTheory]
    [InlineData(@"\\server\share\folder")]
    [InlineData("//server/share/folder")]
    public void AvailableBytes_UncPath_IsUnknown(string path)
    {
        // UNC is a Windows concept: on Unix, @"\\server\share" is a relative file name and "//server" means "/server".
        Skip.IfNot(OperatingSystem.IsWindows(), "UNC paths exist only on Windows.");
        DiskSpace.AvailableBytes(path).Should().BeNull();
    }

    [Fact]
    public void AvailableBytes_InvalidPath_IsUnknownNotThrown() =>
        DiskSpace.AvailableBytes("\0bad").Should().BeNull();

    [Fact]
    public void TryDelete_ExistingMissingAndNull()
    {
        var file = Path.Combine(_dir, "a.tmp");
        File.WriteAllText(file, "x");

        QuietFile.TryDelete(file).Should().BeNull();
        File.Exists(file).Should().BeFalse();
        QuietFile.TryDelete(file).Should().BeNull("a missing file is not an error");
        QuietFile.TryDelete(null).Should().BeNull();
    }

    [SkippableFact]
    public void TryDelete_FileInUse_ReturnsTheErrorInsteadOfThrowing()
    {
        // Unix lets a file be deleted while it is open, so there is no "in use" error to report there.
        Skip.IfNot(OperatingSystem.IsWindows(), "Only Windows refuses to delete an open file.");
        var file = Path.Combine(_dir, "locked.tmp");
        using var held = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);

        QuietFile.TryDelete(file).Should().NotBeNullOrEmpty();
        File.Exists(file).Should().BeTrue();
    }
}
