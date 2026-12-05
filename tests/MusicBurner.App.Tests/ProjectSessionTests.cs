using System.Globalization;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Core.Project;
using MusicBurner.Tags;

namespace MusicBurner.App.Tests;

/// <summary>Project file UI (spec §11.3) and "Save tags to files" (spec §11.2).</summary>
public sealed class ProjectSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-proj-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly LengthProbe _probe = new();

    public ProjectSessionTests()
    {
        Directory.CreateDirectory(_root);
        Localizer.Instance.Language = "en";
    }

    public void Dispose()
    {
        Localizer.Instance.Language = _previousLanguage;
        Directory.Delete(_root, recursive: true);
    }

    private string Audio(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private (TrackListViewModel Tracks, ProjectSession Session) Create()
    {
        var importer = new ImportService(_probe, _ => throw new InvalidDataException("no tags"));
        var tracks = new TrackListViewModel(new BurnProject(), _settings, importer);
        return (tracks, new ProjectSession(tracks, _settings, importer));
    }

    private TrackItem Track(string path, string title)
    {
        var t = new TrackItem { SourcePath = path, SourceFrames = 44100 * 200 };
        t.Own[CdTextField.Title] = title;
        return t;
    }

    [Fact]
    public async Task SaveThenOpen_RoundTripsProjectAndRemeasuresLengths()
    {
        var (tracks, session) = Create();
        var a = Audio("01.flac");
        tracks.ReplaceProject(new BurnProject { DitherSeed = 42 });
        tracks.Header.Set(CdTextField.Title, "Noches de ruta");
        tracks.AddImported(new ImportResult([Track(a, "Luz de neón")], []));
        _settings.Copies = 3;
        var file = Path.Combine(_root, "album.mbproj");

        session.Save(file);
        session.IsDirty.Should().BeFalse();
        session.FilePath.Should().Be(file);

        var (other, otherSession) = Create();
        _settings.Copies = 1;
        _probe.Frames = 44100 * 123;
        await otherSession.OpenAsync(file);

        other.Project.DitherSeed.Should().Be(42);
        other.Header.Get(CdTextField.Title).Should().Be("Noches de ruta");
        other.Rows.Should().ContainSingle().Which.Title.Value.Should().Be("Luz de neón");
        other.Project.Tracks[0].SourceFrames.Should().Be(44100 * 123, "the length is measured again on open");
        _settings.Copies.Should().Be(3, "the project's burn options are applied");
        otherSession.IsDirty.Should().BeFalse();
        otherSession.DisplayName.Should().Be("album");
    }

    [Fact]
    public async Task Open_MissingFile_MarkedAndBlocksRec()
    {
        var (tracks, session) = Create();
        var a = Audio("01.flac");
        var b = Audio("02.flac");
        tracks.AddImported(new ImportResult([Track(a, "A"), Track(b, "B")], []));
        var file = Path.Combine(_root, "p.mbproj");
        session.Save(file);
        File.Delete(b);

        var (other, otherSession) = Create();
        await otherSession.OpenAsync(file);

        other.Rows[1].IsMissing.Should().BeTrue();
        other.HasMissing.Should().BeTrue();
        other.Summary.MissingTracks.Should().Be(1);
    }

    [Fact]
    public async Task Locate_RelinksMissingTrack()
    {
        var (tracks, session) = Create();
        var file = Path.Combine(_root, "p.mbproj");
        tracks.AddImported(new ImportResult([Track(Path.Combine(_root, "gone.flac"), "A")], []));
        session.Save(file);
        var (other, otherSession) = Create();
        await otherSession.OpenAsync(file);
        var row = other.Rows.Single();
        row.IsMissing.Should().BeTrue();

        var found = Audio("found.flac");
        _probe.Frames = 44100 * 61;
        await other.RelinkAsync(row, found);

        row.IsMissing.Should().BeFalse();
        row.Origin.Should().Be("found.flac");
        row.Item.SourceFrames.Should().Be(44100 * 61);
        other.HasMissing.Should().BeFalse();
        otherSession.IsDirty.Should().BeTrue("the path changed");
    }

    [Fact]
    public async Task Locate_UnusableFile_StaysMissing()
    {
        var (tracks, _) = Create();
        var t = Track(Path.Combine(_root, "gone.flac"), "A");
        t.IsMissing = true;
        tracks.AddImported(new ImportResult([t], []));
        _probe.Fail = true;

        var act = () => tracks.RelinkAsync(tracks.Rows[0], Audio("bad.flac"));

        await act.Should().ThrowAsync<InvalidDataException>();
        tracks.Rows[0].IsMissing.Should().BeTrue();
    }

    [Fact]
    public void Dirty_TracksEditsNotSettingsOrLanguage()
    {
        var (tracks, session) = Create();
        session.IsDirty.Should().BeFalse();

        tracks.RefreshAll();
        Localizer.Instance.Language = "es";
        session.IsDirty.Should().BeFalse("re-reading settings or switching language is not an edit");

        tracks.Header.Set(CdTextField.Performer, "Los Faros");
        session.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void New_ClearsProjectAndPath()
    {
        var (tracks, session) = Create();
        tracks.AddImported(new ImportResult([Track(Audio("01.flac"), "A")], []));
        session.Save(Path.Combine(_root, "x.mbproj"));

        session.New();

        tracks.Rows.Should().BeEmpty();
        tracks.Header.Get(CdTextField.Title).Should().BeNull();
        session.FilePath.Should().BeNull();
        session.IsDirty.Should().BeFalse();
        session.DisplayName.Should().Be("Untitled");
    }

    [Fact]
    public async Task Open_InvalidFile_Throws_ProjectUnchanged()
    {
        var (tracks, session) = Create();
        tracks.AddImported(new ImportResult([Track(Audio("01.flac"), "A")], []));
        var bad = Path.Combine(_root, "bad.mbproj");
        File.WriteAllText(bad, "{ not json");

        var act = () => session.OpenAsync(bad);

        await act.Should().ThrowAsync<ProjectFileException>();
        tracks.Rows.Should().ContainSingle();
    }

    [Fact]
    public void Snapshot_TakesBurnOptionsFromSettings()
    {
        var (_, session) = Create();
        _settings.SpeedX = 10;
        _settings.Verify = false;
        _settings.AsciiOnly = true;

        var s = session.Snapshot();

        s.SpeedX.Should().Be(10);
        s.Verify.Should().BeFalse();
        s.AsciiOnly.Should().BeTrue();
    }

    // ---------------------------------------------------------------- Save tags to files

    private sealed class WriteLog
    {
        public List<(string Path, IReadOnlyDictionary<CdTextField, string?> CdText, IReadOnlyDictionary<string, string?> Extra,
            IReadOnlyDictionary<DiscTagField, string?>? Disc)> Calls { get; } = [];

        public TagSaveService Service() => new((p, c, e, d) => Calls.Add((p, c, e, d)));
    }

    /// <summary>A project with one imported track (snapshot taken), album header and some tags.</summary>
    private (BurnProject Project, TrackItem Track) Imported()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        p.Disc.Values[CdTextField.Performer] = "Los Faros";
        p.Disc.Values[CdTextField.Genre] = "Rock";
        var t = Track(Audio("01.flac"), "Luz de neón");
        t.Own[CdTextField.Composer] = "Ana Ruiz";
        t.Extra[ExtraKeys.Year] = "2024";
        t.Extra[ExtraKeys.Comment] = "demo";
        t.Extra[ExtraKeys.TrackNumber] = "1";
        p.Tracks.Add(t);
        t.Imported = TagSaveService.Snapshot(p, t);
        return (p, t);
    }

    [Fact]
    public void TagSave_NothingChangedSinceImport_WritesNothing()
    {
        var log = new WriteLog();
        var (p, _) = Imported();

        TagSaveService.Plan(p).IsEmpty.Should().BeTrue();
        var result = log.Service().SaveAll(p);

        log.Calls.Should().BeEmpty("no file is touched when nothing changed");
        result.Saved.Should().Be(0);
        result.Unchanged.Should().Be(1);
    }

    [Fact]
    public void TagSave_WritesOnlyChangedFields()
    {
        var log = new WriteLog();
        var (p, t) = Imported();
        t.Own[CdTextField.Title] = "Luz de neón (remix)";
        t.Extra[ExtraKeys.Label] = "Sello";
        var cover = Path.Combine(_root, "cover.jpg");
        File.WriteAllBytes(cover, [0xFF, 0xD8, 0xFF, 0xE0, 1, 0xFF, 0xD9]);
        t.Extra[ExtraKeys.Cover] = cover;

        var result = log.Service().SaveAll(p);

        result.Saved.Should().Be(1);
        var call = log.Calls.Single();
        call.CdText.Should().Equal(new Dictionary<CdTextField, string?> { [CdTextField.Title] = "Luz de neón (remix)" });
        call.Extra.Should().Equal(new Dictionary<string, string?>
        {
            [ExtraKeys.Label] = "Sello",
            [ExtraKeys.Cover] = cover,
        });
        call.Disc.Should().BeEmpty("the album header was not changed");
    }

    [Fact]
    public void TagSave_EmptyHeaderField_NeverRemovesTags()
    {
        var log = new WriteLog();
        var (p, t) = Imported();
        p.Disc.Values[CdTextField.Title] = null;
        p.Disc.Values[CdTextField.Performer] = "";
        t.Own[CdTextField.Title] = "Otro título";

        log.Service().SaveAll(p);

        var call = log.Calls.Single();
        call.Disc.Should().BeEmpty("an empty header field removes nothing");
        call.CdText.Should().NotContainKey(CdTextField.Performer, "the inherited performer is only gone from the header");
    }

    [Fact]
    public void TagSave_HeaderChanged_WritesThatAlbumFieldOnly_AndDialogListsKinds()
    {
        var log = new WriteLog();
        var (p, t) = Imported();
        p.Disc.Values[CdTextField.Genre] = "Jazz";
        t.Extra[ExtraKeys.Year] = "2025";

        var plan = TagSaveService.Plan(p);
        plan.DiscFields.Should().Equal(DiscTagField.Genre);
        TagSaveService.DescribeKinds(plan).Should().Be(
            "Track fields: Year" + Environment.NewLine
            + "Album fields (changed in the header, written to every file): Genre");
        Localizer.Instance.Language = "es";
        TagSaveService.DescribeKinds(plan).Should().Contain("Campos de pista: Año").And.Contain("Campos del álbum").And.Contain("Género");
        Localizer.Instance["TagsConfirmText"].Should().Contain("{1}");

        log.Service().SaveAll(p);

        log.Calls.Single().Disc.Should().Equal(new Dictionary<DiscTagField, string?> { [DiscTagField.Genre] = "Jazz" });
    }

    [Fact]
    public void TagSave_HeaderPerformerChanged_InheritingTracksGetIt()
    {
        var log = new WriteLog();
        var (p, _) = Imported();
        p.Disc.Values[CdTextField.Performer] = "Los Faros & Co";

        log.Service().SaveAll(p);

        var call = log.Calls.Single();
        call.CdText.Should().Equal(new Dictionary<CdTextField, string?> { [CdTextField.Performer] = "Los Faros & Co" });
        call.Disc.Should().Equal(new Dictionary<DiscTagField, string?> { [DiscTagField.AlbumArtist] = "Los Faros & Co" });
    }

    [Fact]
    public void TagSave_UserEmptiedValues_RemoveThoseTags()
    {
        var log = new WriteLog();
        var (p, t) = Imported();
        t.Own[CdTextField.Composer] = "";      // explicit empty value
        t.Extra[ExtraKeys.Comment] = null;      // cell emptied

        log.Service().SaveAll(p);

        var call = log.Calls.Single();
        call.CdText.Should().Equal(new Dictionary<CdTextField, string?> { [CdTextField.Composer] = null });
        call.Extra.Should().Equal(new Dictionary<string, string?> { [ExtraKeys.Comment] = null });
    }

    [Fact]
    public void TagSave_SecondSave_WritesNothing()
    {
        var log = new WriteLog();
        var (p, t) = Imported();
        t.Own[CdTextField.Title] = "Nuevo";
        var service = log.Service();

        service.SaveAll(p).Saved.Should().Be(1);
        service.SaveAll(p).Saved.Should().Be(0);

        log.Calls.Should().ContainSingle();
    }

    [Fact]
    public void TagSave_NoSnapshot_WritesNonEmptyValuesOnly()
    {
        var log = new WriteLog();
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Performer] = "Los Faros";
        p.Tracks.Add(Track(Audio("01.flac"), "A"));

        log.Service().SaveAll(p);

        var call = log.Calls.Single();
        call.CdText.Should().Equal(new Dictionary<CdTextField, string?>
        {
            [CdTextField.Title] = "A",
            [CdTextField.Performer] = "Los Faros",
        });
        call.Extra.Should().BeEmpty();
        call.Disc.Should().Equal(new Dictionary<DiscTagField, string?> { [DiscTagField.AlbumArtist] = "Los Faros" });
    }

    [Fact]
    public void TagSave_RealFile_KeepsUnchangedMultiValuedAndOtherTags()
    {
        var path = MusicBurner.Tags.Tests.AudioFixtures.CreateFlac(_root, "multi.flac");
        using (var f = TagLib.File.Create(path))
        {
            var x = (TagLib.Ogg.XiphComment)f.GetTag(TagLib.TagTypes.Xiph, true);
            x.SetField("TITLE", "Old");
            x.SetField("ARTIST", ["Ana", "Luis"]);
            x.SetField("ALBUM", "Disco A");
            x.SetField("GENRE", ["Rock", "Pop"]);
            f.Save();
        }

        // Import as the app does (header from the tags), then change only the title.
        var importer = new ImportService(_probe);
        var tracks = new TrackListViewModel(new BurnProject(), _settings, importer);
        tracks.AddImported(importer.Import([path]));
        tracks.Project.Disc.Values[CdTextField.Genre].Should().Be("Rock; Pop", "the header comes from the tags");
        tracks.Project.Tracks[0].Own[CdTextField.Title] = "New";
        tracks.Project.Disc.Values[CdTextField.Title] = null; // emptied header: must not remove ALBUM

        new TagSaveService().SaveAll(tracks.Project).Saved.Should().Be(1);

        using var after = TagLib.File.Create(path);
        var xc = (TagLib.Ogg.XiphComment)after.GetTag(TagLib.TagTypes.Xiph, false);
        xc.GetField("TITLE").Should().Equal("New");
        xc.GetField("ARTIST").Should().Equal("Ana", "Luis");
        xc.GetField("GENRE").Should().Equal("Rock", "Pop");
        xc.GetField("ALBUM").Should().Equal("Disco A");
    }

    [Fact]
    public void TagSave_NoCoverSet_DoesNotTouchEmbeddedCover()
    {
        IReadOnlyDictionary<string, string?>? extra = null;
        var service = new TagSaveService((_, _, e, _) => extra = e);
        var p = new BurnProject();
        p.Tracks.Add(Track(Audio("01.flac"), "A"));

        service.SaveAll(p);

        extra!.ContainsKey(ExtraKeys.Cover).Should().BeFalse("an absent key leaves the picture untouched");
    }

    [Fact]
    public void TagSave_MissingAndFailingFilesReported()
    {
        var bad = Audio("02.flac");
        var service = new TagSaveService((path, _, _, _) =>
        {
            if (path == bad) throw new IOException("locked");
        });
        var p = new BurnProject();
        p.Tracks.Add(Track(Path.Combine(_root, "gone.flac"), "A"));
        p.Tracks.Add(Track(bad, "B"));
        p.Tracks.Add(Track(Audio("03.flac"), "C"));

        var result = service.SaveAll(p);

        result.Saved.Should().Be(1);
        result.Failed.Select(f => Path.GetFileName(f.Path)).Should().Equal("gone.flac", "02.flac");
        result.Failed[1].Error.Should().Be("locked");
    }

    private sealed class LengthProbe : IAudioProbe
    {
        public long Frames { get; set; } = 44100 * 200;

        public bool Fail { get; set; }

        public AudioInfo Probe(string path)
        {
            if (Fail || !File.Exists(path)) throw new InvalidDataException("cannot decode");
            return new AudioInfo(Frames, "FLAC");
        }
    }
}
