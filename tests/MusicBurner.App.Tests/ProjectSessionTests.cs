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

    [Fact]
    public void TagSave_WritesEffectiveValuesExtraAndDiscTags()
    {
        var calls = new List<(string Path, IReadOnlyDictionary<CdTextField, string?> CdText, IReadOnlyDictionary<string, string?> Extra,
                              IReadOnlyDictionary<DiscTagField, string?>? Disc)>();
        var service = new TagSaveService((p, c, e, d) => calls.Add((p, c, e, d)));
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        p.Disc.Values[CdTextField.Performer] = "Los Faros";
        p.Disc.Values[CdTextField.Genre] = "Rock";
        var t = Track(Audio("01.flac"), "Luz de neón");
        t.Extra[ExtraKeys.Year] = "2024";
        t.Extra[ExtraKeys.Cover] = @"C:\cover.jpg";
        p.Tracks.Add(t);

        var result = service.SaveAll(p);

        result.Saved.Should().Be(1);
        result.Failed.Should().BeEmpty();
        var call = calls.Single();
        call.CdText[CdTextField.Title].Should().Be("Luz de neón");
        call.CdText[CdTextField.Performer].Should().Be("Los Faros", "the inherited value is written explicitly");
        call.CdText[CdTextField.Composer].Should().BeNull();
        call.Extra[ExtraKeys.Year].Should().Be("2024");
        call.Extra[ExtraKeys.Comment].Should().BeNull();
        call.Extra[ExtraKeys.Cover].Should().Be(@"C:\cover.jpg");
        call.Disc![DiscTagField.AlbumTitle].Should().Be("Noches de ruta");
        call.Disc[DiscTagField.AlbumArtist].Should().Be("Los Faros");
        call.Disc[DiscTagField.Genre].Should().Be("Rock");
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
