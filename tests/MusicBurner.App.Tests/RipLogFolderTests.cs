using MusicBurner.App.Services;

namespace MusicBurner.App.Tests;

public sealed class RipLogFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-riplogs-" + Guid.NewGuid().ToString("N"));

    public RipLogFolderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Uses_exe_dir_when_writable()
    {
        var exe = Directory.CreateDirectory(Path.Combine(_root, "exe")).FullName;
        var fallback = Path.Combine(_root, "appdata", "MusicBurner");

        new RipLogFolder(exe, fallback).Resolve().Should().Be(Path.Combine(exe, "Rip logs"));
        Directory.GetFileSystemEntries(exe).Should().BeEmpty("the writability probe leaves nothing behind");
    }

    [Fact]
    public void Falls_back_when_not_writable()
    {
        var missing = Path.Combine(_root, "missing-exe-dir");
        var fallback = Path.Combine(_root, "appdata", "MusicBurner");

        new RipLogFolder(missing, fallback).Resolve().Should().Be(Path.Combine(fallback, "Rip logs"));
    }

    [Fact]
    public void Default_constructor_uses_a_rip_logs_folder()
    {
        Path.GetFileName(new RipLogFolder().Resolve()).Should().Be("Rip logs");
    }

    [Theory]
    [InlineData("HL-DT-ST|DVDRAM GU90N|1.00", "HL-DT-ST|DVDRAM GU90N")]
    [InlineData("HL-DT-ST|DVDRAM GU90N|", "HL-DT-ST|DVDRAM GU90N")]
    [InlineData("id:{1234}", "id:{1234}")]
    public void RipDriveKey_drops_the_firmware_revision(string identity, string key)
    {
        RipDriveKey.FromIdentity(identity).Should().Be(key);
    }
}
