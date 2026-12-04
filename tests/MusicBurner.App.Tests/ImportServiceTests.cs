using System.Globalization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Tests;

public sealed class ImportServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-import-" + Guid.NewGuid().ToString("N"));

    public ImportServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Probe fake: files whose name contains "bad" are rejected; the length is 10 s.</summary>
    private sealed class FakeProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) =>
            Path.GetFileName(path).Contains("bad", StringComparison.Ordinal)
                ? throw new InvalidDataException("Unsupported format.")
                : new AudioInfo(441000, "FLAC");
    }

    private static TrackTags Tags(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return new TrackTags(
            new Dictionary<CdTextField, string>
            {
                [CdTextField.Title] = "Song " + name,
                [CdTextField.Performer] = name == "3" ? "Guest" : "Los Faros",
                [CdTextField.Genre] = "Rock",
            },
            new Dictionary<string, string> { ["Year"] = "2001" },
            "Noches de ruta", "Los Faros", null, null, null, null);
    }

    private string Touch(string relative)
    {
        var p = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, [0]);
        return p;
    }

    private ImportService Service() => new(new FakeProbe(), Tags);

    [Fact]
    public void Import_MixedValidAndInvalid_AddsValidReportsInvalid()
    {
        var good = Touch("1.flac");
        var bad = Touch("bad.flac");
        var missing = Path.Combine(_root, "nope.flac");

        var r = Service().Import([good, bad, missing]);

        r.Added.Should().ContainSingle().Which.SourcePath.Should().Be(good);
        r.Added[0].SourceFrames.Should().Be(441000);
        r.Rejected.Select(x => x.Path).Should().BeEquivalentTo([bad, missing]);
        r.Rejected.Single(x => x.Path == bad).Reason.Should().Be("Unsupported format.");
        r.Rejected.Should().OnlyContain(x => !string.IsNullOrWhiteSpace(x.Reason));
    }

    [Fact]
    public void Import_Folder_NaturalOrder()
    {
        Touch(@"album\10.mp3");
        Touch(@"album\2.mp3");
        Touch(@"album\1.mp3");
        Touch(@"album\cover.jpg");
        Touch(@"album\sub\3.mp3");

        var r = Service().Import([Path.Combine(_root, "album")]);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("1.mp3", "2.mp3", "10.mp3", "3.mp3");
        r.Rejected.Should().BeEmpty("non-audio files inside a folder are skipped silently");
    }

    [Fact]
    public void NaturalComparer_OrdersDigitRunsByValue()
    {
        string[] names = ["track10", "Track2", "track1", "track02b", "a"];
        names.Order(NaturalComparer.Instance).Should().Equal("a", "track1", "Track2", "track02b", "track10");
    }

    [Fact]
    public void Import_MapsTagsToTrack_GenreGoesToDisc()
    {
        var r = Service().Import([Touch("1.flac")]);

        var t = r.Added.Single();
        t.Own[CdTextField.Title].Should().Be("Song 1");
        t.Own.Should().NotContainKey(CdTextField.Genre);
        t.Extra["Year"].Should().Be("2001");
        r.DiscDefaults[CdTextField.Genre].Should().Be("Rock");
    }

    [Fact]
    public void Import_FirstTracks_SetDiscDefaultsFromTags()
    {
        var settings = new AppSettings(CultureInfo.InvariantCulture);
        var vm = new TrackListViewModel(new BurnProject(), settings, Service());

        vm.Import([Touch("1.flac"), Touch("2.flac"), Touch("3.flac")]);

        vm.Header.Title.Value.Should().Be("Noches de ruta");
        vm.Header.Performer.Value.Should().Be("Los Faros");
        vm.Header.Genre.Value.Should().Be("Rock");
        vm.Rows.Should().HaveCount(3);
        vm.Rows[0].IsInherited(CdTextField.Performer).Should().BeTrue("equal to the album performer");
        vm.Rows[2].Performer.Value.Should().Be("Guest");
        vm.Rows[2].IsInherited(CdTextField.Performer).Should().BeFalse();
        vm.Rows[0].IsInherited(CdTextField.Title).Should().BeFalse();

        // Later imports do not overwrite the header.
        vm.Header.Title.Value = "Mi recopilación";
        vm.Import([Touch(@"more\4.flac")]);
        vm.Header.Title.Value.Should().Be("Mi recopilación");
        vm.Rows.Select(r => r.Number).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public void Import_UsesDefaultPauseFromSettings()
    {
        var settings = new AppSettings(CultureInfo.InvariantCulture) { PauseSectors = 150 };
        var vm = new TrackListViewModel(new BurnProject(), settings, Service());

        vm.Import([Touch("1.flac")]);

        vm.Project.Tracks[0].PauseBeforeSectors.Should().Be(150);
    }
}
