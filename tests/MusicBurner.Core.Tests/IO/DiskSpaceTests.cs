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

    [Theory]
    [InlineData(@"\\server\share\folder")]
    [InlineData("//server/share/folder")]
    public void AvailableBytes_UncPath_IsUnknown(string path) =>
        DiskSpace.AvailableBytes(path).Should().BeNull();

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

    [Fact]
    public void TryDelete_FileInUse_ReturnsTheErrorInsteadOfThrowing()
    {
        var file = Path.Combine(_dir, "locked.tmp");
        using var held = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);

        QuietFile.TryDelete(file).Should().NotBeNullOrEmpty();
        File.Exists(file).Should().BeTrue();
    }
}
