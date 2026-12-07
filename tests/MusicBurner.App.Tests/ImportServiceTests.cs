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

    /// <summary>Tag reader with track/disc numbers from a map of file names (absent entry: no numbers).</summary>
    private static Func<string, TrackTags> Numbered(Dictionary<string, (string? Track, string? Disc)> numbers) => path =>
    {
        var extra = new Dictionary<string, string>();
        if (numbers.TryGetValue(Path.GetFileName(path), out var n))
        {
            if (n.Track is not null) extra[ExtraKeys.TrackNumber] = n.Track;
            if (n.Disc is not null) extra[ExtraKeys.DiscNumber] = n.Disc;
        }

        return new TrackTags(new Dictionary<CdTextField, string>(), extra, null, null, null, null, null, null);
    };

    [Fact]
    public void Import_AllFilesNumbered_OrdersByDiscThenTrack()
    {
        foreach (var f in new[] { "b", "a", "c", "d" }) Touch($@"a\{f}.flac");
        var service = new ImportService(new FakeProbe(), Numbered(new()
        {
            ["a.flac"] = ("2", "2"),
            ["b.flac"] = ("1", "2"),
            ["c.flac"] = ("10/12", "1/2"),
            ["d.flac"] = ("3", "1"),
        }));

        var r = service.Import([Path.Combine(_root, "a")]);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("d.flac", "c.flac", "b.flac", "a.flac");
    }

    [Fact]
    public void Import_TrackNumbersWithoutDisc_OrdersByTrack()
    {
        Touch(@"a\x.flac");
        Touch(@"a\y.flac");
        var service = new ImportService(new FakeProbe(), Numbered(new() { ["x.flac"] = ("2", null), ["y.flac"] = ("1", null) }));

        service.Import([Path.Combine(_root, "a")]).Added.Select(t => Path.GetFileName(t.SourcePath))
               .Should().Equal("y.flac", "x.flac");
    }

    [Theory]
    [InlineData(false)] // one file has no track number
    [InlineData(true)]  // two files share disc 1 / track 1 (two albums dropped together)
    public void Import_NumbersIncompleteOrAmbiguous_KeepsNaturalNameOrder(bool duplicate)
    {
        Touch(@"a\1.flac");
        Touch(@"a\2.flac");
        Touch(@"a\10.flac");
        var numbers = new Dictionary<string, (string?, string?)>
        {
            ["1.flac"] = ("3", null),
            ["2.flac"] = ("1", null),
        };
        if (duplicate) numbers["10.flac"] = ("1", null);
        var service = new ImportService(new FakeProbe(), Numbered(numbers));

        service.Import([Path.Combine(_root, "a")]).Added.Select(t => Path.GetFileName(t.SourcePath))
               .Should().Equal("1.flac", "2.flac", "10.flac");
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
    public void Import_ExplicitFiles_NaturalOrder()
    {
        var ten = Touch("10.flac");
        var two = Touch("2.flac");
        var one = Touch("1.flac");

        var r = Service().Import([ten, two, one]);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("1.flac", "2.flac", "10.flac");
    }

    [Fact]
    public void Import_Over99Tracks_RejectsExtrasWithReason()
    {
        var files = new[] { Touch("1.flac"), Touch("2.flac"), Touch("3.flac") };

        var r = Service().Import(files, existingTracks: 98);

        r.Added.Should().ContainSingle();
        var entry = r.Rejected.Should().ContainSingle("the overflow is reported once").Subject;
        entry.Path.Should().Be(files[1]);
        entry.Reason.Should().Contain("99").And.Contain("2");
    }

    [Fact]
    public void Import_NearTheLimit_AFailedFileDoesNotTakeAPlace()
    {
        var files = new[] { Touch("1.flac"), Touch("2 bad.flac"), Touch("3.flac"), Touch("4.flac") };

        var r = Service().Import(files, existingTracks: 97);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("1.flac", "3.flac");
        r.Rejected.Select(x => x.Path).Should().Equal(files[1], files[3]);
        r.Rejected[1].Reason.Should().Contain("99").And.Contain("1");
    }

    [Fact]
    public void Import_ProbesSeveralFilesAtOnce_AndKeepsTheOrder()
    {
        var files = Enumerable.Range(1, 8).Select(i => Touch($"{i}.flac")).ToArray();
        var probe = new SlowProbe();

        var r = new ImportService(probe, Tags).Import(files);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal(files.Select(Path.GetFileName));
        if (Environment.ProcessorCount > 1)
        {
            probe.MaxConcurrent.Should().BeGreaterThan(1, "files are decoded in parallel");
        }

        probe.MaxConcurrent.Should().BeLessThanOrEqualTo(4, "at most 4 files at once");
    }

    /// <summary>Takes 50 ms per file and records how many probes ran at the same time.</summary>
    private sealed class SlowProbe : IAudioProbe
    {
        private int _running;
        private int _max;

        public int MaxConcurrent => Volatile.Read(ref _max);

        public AudioInfo Probe(string path)
        {
            var now = Interlocked.Increment(ref _running);
            int seen;
            while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen)
            {
            }

            Thread.Sleep(50);
            Interlocked.Decrement(ref _running);
            return new AudioInfo(441000, "FLAC");
        }
    }

    [Theory]
    [InlineData(@"C:\m\01 Luz de neón.flac", "01 Luz de neón")] // no separator: kept
    [InlineData(@"C:\m\99 Luftballons.mp3", "99 Luftballons")]
    [InlineData(@"C:\m\01_Intro.flac", "Intro")]
    [InlineData(@"C:\m\01 - Luz de neón.mp3", "Luz de neón")]
    [InlineData(@"C:\m\3. Marea alta.wav", "Marea alta")]
    [InlineData(@"C:\m\10.mp3", "10")]
    [InlineData(@"C:\m\1999 remix.mp3", "1999 remix")]
    [InlineData(@"C:\m\Sin número.ogg", "Sin número")]
    public void TitleFromFileName_StripsExtensionAndTrackNumber(string path, string title) =>
        ImportService.TitleFromFileName(path).Should().Be(title);

    [Fact]
    public void Import_NoTitleTag_TitleFromFileName_IsrcNormalized()
    {
        var file = Touch("07 - Ventanilla.flac");
        var svc = new ImportService(new FakeProbe(), _ => new TrackTags(
            new Dictionary<CdTextField, string> { [CdTextField.Isrc] = "es-a01-24-00007" },
            new Dictionary<string, string>(), null, null, null, null, null, null));

        var t = svc.Import([file]).Added.Single();

        t.Own[CdTextField.Title].Should().Be("Ventanilla");
        t.Own[CdTextField.Isrc].Should().Be("ESA012400007");
    }

    [SkippableFact]
    public void Import_Folder_DoesNotFollowJunctions()
    {
        Touch(@"album\1.flac");
        Touch(@"outside\9.flac");
        var link = Path.Combine(_root, "album", "link");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.Combine(_root, "outside")}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        using (var p = System.Diagnostics.Process.Start(psi)!) p.WaitForExit();
        Skip.IfNot(Directory.Exists(link), "junctions not available");

        try
        {
            var r = Service().Import([Path.Combine(_root, "album")]);

            r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("1.flac");
            r.Rejected.Should().ContainSingle(x => x.Path == link, "a skipped link is reported");
        }
        finally
        {
            Directory.Delete(link); // removes the junction only
        }
    }

    [Fact]
    public void Import_Folder_SkipsOnlyLinkedSubfolders_AndReportsThem()
    {
        Touch(@"album\1.flac");
        Touch(@"album\cd2\2.flac"); // plain (e.g. OneDrive placeholder) folder: walked
        Touch(@"album\linked\9.flac");
        var svc = new ImportService(new FakeProbe(), Tags, isLinkedFolder: p => Path.GetFileName(p) == "linked");

        var r = svc.Import([Path.Combine(_root, "album")]);

        r.Added.Select(t => Path.GetFileName(t.SourcePath)).Should().Equal("1.flac", "2.flac");
        r.Rejected.Should().ContainSingle().Which.Path.Should().Be(Path.Combine(_root, "album", "linked"));
    }

    [Fact]
    public void IsLinkedFolder_PlainFolder_False()
    {
        Directory.CreateDirectory(Path.Combine(_root, "plain"));
        ImportService.IsLinkedFolder(Path.Combine(_root, "plain")).Should().BeFalse();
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
