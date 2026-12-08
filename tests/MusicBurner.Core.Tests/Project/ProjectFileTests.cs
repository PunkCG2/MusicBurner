using System.Text.Json.Nodes;
using MusicBurner.Core.Model;
using MusicBurner.Core.Project;

namespace MusicBurner.Core.Tests.Project;

public sealed class ProjectFileTests : IDisposable
{
    private readonly string _root;

    public ProjectFileTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mb-proj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "music", "sub"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static readonly BurnSettingsSnapshot Settings = new(
        SpeedX: 16,
        DefaultPauseSectors: 150,
        InitialSilenceSectors: 225,
        Rg: ReplayGainMode.Album,
        Verify: true,
        Copies: 2,
        CdTextLanguage: 0x0A,
        AsciiOnly: true,
        VerifyMode: VerifyMode.Quick);

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        File.WriteAllBytes(path, [0]);
        return path;
    }

    private (BurnProject Project, TrackItem T1, TrackItem T2) Sample()
    {
        var p = new BurnProject { InitialSilenceSectors = 300, DitherSeed = 12345 };
        p.Disc.Values[CdTextField.Title] = "Album";
        p.Disc.Values[CdTextField.Performer] = "Disc Artist";
        p.Disc.Values[CdTextField.Message] = "";

        var t1 = new TrackItem { SourcePath = Touch("music", "01 á.flac"), PauseBeforeSectors = 0 };
        t1.Own[CdTextField.Title] = "One";
        t1.Own[CdTextField.Performer] = null; // inherits
        t1.Own[CdTextField.Composer] = ""; // explicit empty
        t1.Own[CdTextField.Isrc] = "USABC2400001";
        t1.Extra["Year"] = "1999";
        t1.Extra["Comment"] = null;

        var t2 = new TrackItem { SourcePath = Touch("music", "sub", "02.mp3"), PauseBeforeSectors = 75 };
        t2.Own[CdTextField.Performer] = "Guest";

        p.Tracks.Add(t1);
        p.Tracks.Add(t2);
        return (p, t1, t2);
    }

    [SkippableFact]
    public void Save_OverReadOnlyFile_Fails_AndLeavesNoTempFile()
    {
        // On Unix, renaming over a read-only file is allowed (the folder's permissions decide), so the save succeeds.
        Skip.IfNot(OperatingSystem.IsWindows(), "Only Windows refuses to replace a read-only file.");
        var (p, _, _) = Sample();
        var file = Path.Combine(_root, "locked.mbproj");
        File.WriteAllText(file, "{}");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            var save = () => ProjectFile.Save(p, Settings, file);

            save.Should().Throw<UnauthorizedAccessException>();
            File.Exists(file + ".tmp").Should().BeFalse("a failed save cleans up its temp file");
            File.ReadAllText(file).Should().Be("{}", "the project on disk is untouched");
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesInheritanceOwnVsInherited()
    {
        var (p, t1, t2) = Sample();
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);
        var (q, s) = ProjectFile.Load(file);

        s.Should().Be(Settings with { InitialSilenceSectors = 300 }); // project value is authoritative
        q.InitialSilenceSectors.Should().Be(300);
        q.DitherSeed.Should().Be(12345);
        q.Disc.Values.Should().BeEquivalentTo(p.Disc.Values);
        q.Tracks.Should().HaveCount(2);

        var r1 = q.Tracks[0];
        var r2 = q.Tracks[1];
        r1.SourcePath.Should().Be(Path.GetFullPath(t1.SourcePath));
        r2.SourcePath.Should().Be(Path.GetFullPath(t2.SourcePath));
        r1.IsMissing.Should().BeFalse();
        r2.PauseBeforeSectors.Should().Be(75);

        // Inherited (null) stays inherited; explicit "" stays explicit.
        (r1.Own.TryGetValue(CdTextField.Performer, out var perf) ? perf : null).Should().BeNull();
        q.Effective(r1, CdTextField.Performer).Should().Be("Disc Artist");
        r1.Own[CdTextField.Composer].Should().Be("");
        q.Effective(r1, CdTextField.Composer).Should().Be("");
        r1.Own[CdTextField.Title].Should().Be("One");
        r1.Own[CdTextField.Isrc].Should().Be("USABC2400001");
        q.Effective(r2, CdTextField.Performer).Should().Be("Guest");
        q.Effective(r2, CdTextField.Title).Should().Be("Album");

        r1.Extra["Year"].Should().Be("1999");
        r1.Extra.Should().ContainKey("Comment").WhoseValue.Should().BeNull();
    }

    [Fact]
    public void Load_OlderFileWithoutVerifyMode_DefaultsToFull()
    {
        var (p, _, _) = Sample();
        var file = Path.Combine(_root, "old.mbproj");
        ProjectFile.Save(p, Settings, file);
        var node = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        node["settings"]!["verifyMode"]!.GetValue<string>().Should().Be("Quick");
        node["settings"]!.AsObject().Remove("verifyMode").Should().BeTrue();
        File.WriteAllText(file, node.ToJsonString());

        var (_, s) = ProjectFile.Load(file);

        s.VerifyMode.Should().Be(VerifyMode.Full);
        s.Verify.Should().BeTrue();
    }

    [Fact]
    public void SaveLoad_TagSnapshot_RoundTrips_AndIsOptional()
    {
        var (p, t1, _) = Sample();
        t1.Imported = new TagSnapshot(
            new Dictionary<CdTextField, string?> { [CdTextField.Title] = "One", [CdTextField.Composer] = null },
            new Dictionary<string, string?> { ["Year"] = "1999" },
            new Dictionary<CdTextField, string?> { [CdTextField.Title] = "Album", [CdTextField.Genre] = null });
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);
        var (q, _) = ProjectFile.Load(file);

        var snap = q.Tracks[0].Imported!;
        snap.TrackValue(CdTextField.Title).Should().Be("One");
        snap.TrackValue(CdTextField.Composer).Should().BeNull();
        snap.ExtraValue("Year").Should().Be("1999");
        snap.DiscValue(CdTextField.Title).Should().Be("Album");
        q.Tracks[1].Imported.Should().BeNull("a track without a snapshot stays without one");
        File.ReadAllText(file).Split("\"imported\"").Should().HaveCount(2, "no \"imported\": null is written");
    }

    [Fact]
    public void SaveLoad_DiscCover_RoundTripsRelative()
    {
        var (p, _, _) = Sample();
        p.Disc.Cover = Touch("music", "cover á.jpg");
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);
        var (q, _) = ProjectFile.Load(file);

        q.Disc.Cover.Should().Be(Path.GetFullPath(p.Disc.Cover));
        JsonNode.Parse(File.ReadAllText(file))!["discCover"]!.GetValue<string>().Should().Be("music/cover á.jpg");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SaveLoad_DiscCover_NullAndRemovedRoundTrip(string? cover)
    {
        var (p, _, _) = Sample();
        p.Disc.Cover = cover;
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);
        var (q, _) = ProjectFile.Load(file);

        q.Disc.Cover.Should().Be(cover);
        File.ReadAllText(file).Contains("\"discCover\"", StringComparison.Ordinal).Should().Be(cover is not null, "null is not written");
    }

    [Fact]
    public void Load_FileWithoutDiscCover_HasNoAlbumCover()
    {
        var (p, _, _) = Sample();
        var file = Path.Combine(_root, "disc.mbproj");
        ProjectFile.Save(p, Settings, file);
        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json.Remove("discCover");
        File.WriteAllText(file, json.ToJsonString());

        ProjectFile.Load(file).Project.Disc.Cover.Should().BeNull();
    }

    [Fact]
    public void Save_PathsRelativeWithForwardSlash()
    {
        var (p, _, _) = Sample();
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);

        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["version"]!.GetValue<int>().Should().Be(1);
        var tracks = json["tracks"]!.AsArray();
        tracks[0]!["path"]!.GetValue<string>().Should().Be("music/01 á.flac");
        tracks[1]!["path"]!.GetValue<string>().Should().Be("music/sub/02.mp3");
    }

    [Fact]
    public void Save_FileAboveProjectFolder_UsesDotDot()
    {
        var (p, _, _) = Sample();
        Directory.CreateDirectory(Path.Combine(_root, "projects"));
        var file = Path.Combine(_root, "projects", "disc.mbproj");

        ProjectFile.Save(p, Settings, file);

        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["tracks"]![1]!["path"]!.GetValue<string>().Should().Be("../music/sub/02.mp3");
        ProjectFile.Load(file).Project.Tracks[1].IsMissing.Should().BeFalse();
    }

    [Fact]
    public void Load_MissingFile_MarksTrackMissing()
    {
        var (p, t1, _) = Sample();
        var file = Path.Combine(_root, "disc.mbproj");
        ProjectFile.Save(p, Settings, file);
        File.Delete(t1.SourcePath);

        var (q, _) = ProjectFile.Load(file);

        q.Tracks.Should().HaveCount(2);
        q.Tracks[0].IsMissing.Should().BeTrue();
        q.Tracks[0].SourcePath.Should().Be(Path.GetFullPath(t1.SourcePath));
        q.Tracks[0].Own[CdTextField.Title].Should().Be("One");
        q.Tracks[1].IsMissing.Should().BeFalse();
    }

    [Fact]
    public void Load_FutureVersion_ThrowsClearError()
    {
        var file = Path.Combine(_root, "future.mbproj");
        File.WriteAllText(file, """{ "version": 2, "tracks": [] }""");

        var act = () => ProjectFile.Load(file);

        act.Should().Throw<ProjectFileException>()
            .WithMessage("*version 2*")
            .WithMessage("*version 1*");
    }

    [Fact]
    public void Load_MissingVersion_Throws()
    {
        var file = Path.Combine(_root, "bad.mbproj");
        File.WriteAllText(file, """{ "tracks": [] }""");

        var act = () => ProjectFile.Load(file);

        act.Should().Throw<ProjectFileException>();
    }

    [Fact]
    public void Load_NotJson_Throws()
    {
        var file = Path.Combine(_root, "bad.mbproj");
        File.WriteAllText(file, "not json");

        var act = () => ProjectFile.Load(file);

        act.Should().Throw<ProjectFileException>();
    }

    [Fact]
    public void Save_JsonIsHumanReadable_EnumsAsNames()
    {
        var (p, _, _) = Sample();
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);

        var text = File.ReadAllText(file);
        text.Should().Contain("\"rg\": \"Album\"");
        text.Should().Contain("\"Title\": \"Album\"");
        text.Should().NotContain("\"Performer\": null");
    }

    private static readonly string MinimalSettings =
        """{ "speedX": 8, "defaultPauseSectors": 0, "initialSilenceSectors": 100, "rg": "Off", "verify": false, "copies": 1, "cdTextLanguage": 10, "asciiOnly": false }""";

    [Fact]
    public void Save_SnapshotInitialSilenceDiffers_ProjectValueWins()
    {
        var (p, _, _) = Sample(); // project 300, snapshot 225
        var file = Path.Combine(_root, "disc.mbproj");

        ProjectFile.Save(p, Settings, file);

        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["settings"]!["initialSilenceSectors"]!.GetValue<int>().Should().Be(300);
        var (q, s) = ProjectFile.Load(file);
        q.InitialSilenceSectors.Should().Be(300);
        s.InitialSilenceSectors.Should().Be(300);
        s.Should().Be(Settings with { InitialSilenceSectors = 300 });
    }

    [Fact]
    public void Load_StoredValuesDiffer_ProjectValueWins()
    {
        var file = Path.Combine(_root, "hand.mbproj");
        File.WriteAllText(file, $$"""{ "version": 1, "initialSilenceSectors": 450, "settings": {{MinimalSettings}}, "tracks": [] }""");

        var (q, s) = ProjectFile.Load(file);

        q.InitialSilenceSectors.Should().Be(450);
        s.InitialSilenceSectors.Should().Be(450);
    }

    [Fact]
    public void Load_MissingTopLevelInitialSilence_KeepsModelDefault225()
    {
        var file = Path.Combine(_root, "hand.mbproj");
        File.WriteAllText(file, $$"""{ "version": 1, "settings": {{MinimalSettings}}, "tracks": [] }""");

        var (q, s) = ProjectFile.Load(file);

        q.InitialSilenceSectors.Should().Be(225);
        s.InitialSilenceSectors.Should().Be(225);
    }

    [Fact]
    public void Load_NullTrackEntry_Throws()
    {
        var file = Path.Combine(_root, "hand.mbproj");
        File.WriteAllText(file, $$"""{ "version": 1, "settings": {{MinimalSettings}}, "tracks": [null] }""");

        var act = () => ProjectFile.Load(file);

        act.Should().Throw<ProjectFileException>().WithMessage("*null track*");
    }

    // ---------------------------------------------------------------- Hostile project files

    private string Hand(string tracksJson, string extra = "")
    {
        var file = Path.Combine(_root, "hand-" + Guid.NewGuid().ToString("N") + ".mbproj");
        File.WriteAllText(file, $$"""{ "version": 1, "settings": {{MinimalSettings}}{{extra}}, "tracks": {{tracksJson}} }""");
        return file;
    }

    [Theory]
    [InlineData("//evil.example/s/a.mp3")]
    [InlineData(@"\\\\evil.example\\s\\a.mp3")] // JSON text of \\evil.example\s\a.mp3
    public void Load_NetworkTrackPath_ThrowsWithHost_UnlessAllowed(string stored)
    {
        var file = Hand($$"""[ { "path": "{{stored}}" } ]""");

        var act = () => ProjectFile.Load(file);

        act.Should().Throw<ProjectNetworkPathsException>().Which.Hosts.Should().Equal("evil.example");
        if (OperatingSystem.IsWindows())
        {
            ProjectFile.Load(file, allowNetworkPaths: true).Project.Tracks.Should().ContainSingle();
        }
    }

    [Fact]
    public void Load_NetworkCoverPaths_AreChecked()
    {
        var disc = Hand("[]", """, "discCover": "//a.example/s/c.jpg" """);
        var track = Hand("""[ { "path": "x.mp3", "extra": { "Cover": "//b.example/s/c.jpg" } } ]""");

        FluentActions.Invoking(() => ProjectFile.Load(disc)).Should().Throw<ProjectNetworkPathsException>()
            .Which.Hosts.Should().Equal("a.example");
        FluentActions.Invoking(() => ProjectFile.Load(track)).Should().Throw<ProjectNetworkPathsException>()
            .Which.Hosts.Should().Equal("b.example");
    }

    [Theory]
    [InlineData("//./PhysicalDrive0")]
    [InlineData("//?/C:/a.mp3")]
    public void Load_DevicePath_Throws(string stored)
    {
        var file = Hand($$"""[ { "path": "{{stored}}" } ]""");

        FluentActions.Invoking(() => ProjectFile.Load(file, allowNetworkPaths: true))
            .Should().Throw<ProjectFileException>().WithMessage("*device path*");
    }

    [Fact]
    public void Load_TooManyTracks_Throws()
    {
        var tracks = "[" + string.Join(",", Enumerable.Range(0, ProjectFile.MaxTracks + 1).Select(i => $$"""{ "path": "t{{i}}.mp3" }""")) + "]";

        FluentActions.Invoking(() => ProjectFile.Load(Hand(tracks)))
            .Should().Throw<ProjectFileException>().WithMessage("*at most 99*");
    }

    [Fact]
    public void Load_OutOfRangeNumbers_AreClamped()
    {
        var file = Path.Combine(_root, "range.mbproj");
        File.WriteAllText(file, """
            { "version": 1, "initialSilenceSectors": -5000,
              "settings": { "speedX": -3, "defaultPauseSectors": 99999, "initialSilenceSectors": 0, "rg": "Off",
                            "verify": false, "copies": 100000, "cdTextLanguage": 10, "asciiOnly": false },
              "tracks": [ { "path": "a.mp3", "pauseBeforeSectors": -7 }, { "path": "b.mp3", "pauseBeforeSectors": 99999 } ] }
            """);

        var (p, s) = ProjectFile.Load(file);

        p.InitialSilenceSectors.Should().Be(0);
        p.Tracks.Select(t => t.PauseBeforeSectors).Should().Equal(0, ProjectFile.MaxSilenceSectors);
        s.DefaultPauseSectors.Should().Be(ProjectFile.MaxSilenceSectors);
        s.Copies.Should().Be(ProjectFile.MaxCopies);
        s.SpeedX.Should().Be(0);
    }

    [Fact]
    public void TrackCover_IsStoredRelative_AndResolvedOnLoad()
    {
        var (p, t1, _) = Sample();
        var cover = Touch("music", "front.jpg");
        t1.Extra[ProjectFile.CoverKey] = cover;
        t1.Imported = new TagSnapshot(new Dictionary<CdTextField, string?>(),
            new Dictionary<string, string?> { [ProjectFile.CoverKey] = cover }, new Dictionary<CdTextField, string?>());
        var file = Path.Combine(_root, "cover.mbproj");

        ProjectFile.Save(p, Settings, file);
        File.ReadAllText(file).Should().Contain("\"Cover\": \"music/front.jpg\"");
        var (loaded, _) = ProjectFile.Load(file);

        loaded.Tracks[0].Extra[ProjectFile.CoverKey].Should().Be(cover);
        loaded.Tracks[0].Imported!.Extra[ProjectFile.CoverKey].Should().Be(cover);
    }
}