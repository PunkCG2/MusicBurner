using System.Globalization;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Tests;

/// <summary>Album and track cover art: inheritance, picking, "Save tags to files" and the project file.</summary>
public sealed class CoverArtTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7, 0xFF, 0xD9];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] Embedded = [0xFF, 0xD8, 0xFF, 0xE1, 1, 2, 0xFF, 0xD9];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mb-cover-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly List<string> _embeddedReads = [];

    public CoverArtTests()
    {
        Directory.CreateDirectory(_root);
        Localizer.Instance.Language = "en";
    }

    public void Dispose()
    {
        Localizer.Instance.Language = _previousLanguage;
        Directory.Delete(_root, recursive: true);
    }

    private string File(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Three imported tracks (snapshots taken); the first file "has" an embedded cover.</summary>
    private TrackListViewModel Create(bool firstHasEmbedded = true)
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        var vm = new TrackListViewModel(p, _settings, readEmbeddedCover: path =>
        {
            _embeddedReads.Add(path);
            return firstHasEmbedded && path.EndsWith("01.flac", StringComparison.Ordinal) ? Embedded : null;
        });
        var added = Enumerable.Range(1, 3).Select(i =>
        {
            var t = new TrackItem { SourcePath = File($"{i:00}.flac", [0]), SourceFrames = 44100 * 200 };
            t.Own[CdTextField.Title] = $"Song {i}";
            return t;
        }).ToList();
        vm.AddImported(new ImportResult(added, []));
        return vm;
    }

    private sealed class FakePicker(string? answer) : IImagePicker
    {
        public List<string> Titles { get; } = [];

        public Task<string?> PickImageAsync(string title)
        {
            Titles.Add(title);
            return Task.FromResult(answer);
        }
    }

    private sealed class WriteLog
    {
        public List<(string Path, IReadOnlyDictionary<string, string?> Extra)> Calls { get; } = [];

        public TagSaveService Service() => new((p, _, e, _) => Calls.Add((p, e)));

        public string? CoverOf(string path) =>
            Calls.Where(c => c.Path == path).Select(c => c.Extra.TryGetValue(ExtraKeys.Cover, out var v) ? v : "<absent>").Single();
    }

    // ---------------------------------------------------------------- Inheritance

    [Fact]
    public void AlbumCover_InheritedByTracksWithoutOwnCover()
    {
        var vm = Create();
        var album = File("album.jpg", Jpeg);
        var own = File("own.png", Png);
        vm.Rows[1].SetExtra(ExtraKeys.Cover, own);

        vm.Header.SetCover(album);

        vm.Rows[0].EffectiveCover.Should().Be(album);
        vm.Rows[0].CoverIsInherited.Should().BeTrue();
        vm.Rows[0].CoverName.Should().Be("album.jpg");
        vm.Rows[0].CoverTip.Should().Contain(album);
        vm.Rows[1].EffectiveCover.Should().Be(own);
        vm.Rows[1].CoverIsInherited.Should().BeFalse();
        vm.Rows[1].HasOwnCover.Should().BeTrue();

        vm.ClearTrackCover(vm.Rows[1]);

        vm.Rows[1].EffectiveCover.Should().Be(album, "a cleared own cover inherits the album cover again");
        vm.Rows[1].HasOwnCover.Should().BeFalse();
    }

    [Fact]
    public void AlbumCoverChange_NotifiesRowsAndProject()
    {
        var vm = Create();
        var changed = 0;
        vm.Changed += (_, _) => changed++;
        var rowProps = new List<string?>();
        vm.Rows[2].PropertyChanged += (_, e) => rowProps.Add(e.PropertyName);

        vm.Header.SetCover(File("album.jpg", Jpeg));

        changed.Should().Be(1);
        rowProps.Should().Contain(nameof(TrackRowViewModel.CoverName));
    }

    [Fact]
    public void NoCover_TracksShowNothing()
    {
        var vm = Create();

        vm.Rows[0].EffectiveCover.Should().BeNull();
        vm.Rows[0].CoverName.Should().BeEmpty();
        vm.Rows[0].CoverIsInherited.Should().BeFalse();
    }

    // ---------------------------------------------------------------- Album header thumbnail

    [Fact]
    public void HeaderPreview_FirstTrackEmbeddedCover_WhenNoneSet()
    {
        var vm = Create();

        vm.Header.Cover.Should().BeNull();
        vm.Header.CoverPreview.Should().Equal(Embedded);
        vm.Header.HasCoverPreview.Should().BeTrue();
        vm.Header.CanRemoveCover.Should().BeTrue();
        vm.Header.CoverTip.Should().Be(Localizer.Instance["CoverEmbeddedTip"]);
        _ = vm.Header.CoverPreview;
        _embeddedReads.Should().ContainSingle("the embedded cover is read once, not on every binding");
    }

    [Fact]
    public void HeaderPreview_ChosenImage_ThenRemoved()
    {
        var vm = Create();
        var album = File("album.png", Png);

        vm.Header.SetCover(album);
        vm.Header.CoverPreview.Should().Equal(Png);
        vm.Header.CoverTip.Should().Be(album);

        vm.RemoveAlbumCover();

        vm.Header.Cover.Should().Be("", "the first file has a cover of its own: removing means removing it from the files");
        vm.Header.CoverPreview.Should().BeNull();
        vm.Header.IsCoverRemoved.Should().BeTrue();
        vm.Header.CanRemoveCover.Should().BeFalse();
        vm.Rows[0].CoverName.Should().Be(Localizer.Instance["CoverRemovedShort"]);

        vm.RestoreAlbumCover();

        vm.Header.Cover.Should().BeNull();
        vm.Header.CoverPreview.Should().Equal(Embedded);
    }

    [Fact]
    public void Remove_ChosenImageWithoutEmbeddedCover_JustUnsets()
    {
        var vm = Create(firstHasEmbedded: false);
        vm.Header.SetCover(File("album.png", Png));

        vm.RemoveAlbumCover();

        vm.Header.Cover.Should().BeNull("there is nothing in the files to remove");
        vm.Header.HasCoverPreview.Should().BeFalse();
        vm.Header.CanRemoveCover.Should().BeFalse();
    }

    // ---------------------------------------------------------------- Picker

    [Fact]
    public async Task PickAlbumCover_SetsDiscCover()
    {
        var vm = Create();
        var album = File("album.jpg", Jpeg);
        var picker = new FakePicker(album);

        var r = await vm.PickAlbumCoverAsync(picker);

        r.Should().Be(new CoverPickResult(true, album, null, null));
        vm.Project.Disc.Cover.Should().Be(album);
        picker.Titles.Should().Equal(Localizer.Instance["CoverPickAlbumTitle"]);
    }

    [Fact]
    public async Task PickTrackCover_SetsOwnCover()
    {
        var vm = Create();
        var own = File("own.png", Png);

        var r = await vm.PickTrackCoverAsync(vm.Rows[2], new FakePicker(own));

        r.Applied.Should().BeTrue();
        vm.Project.Tracks[2].Extra[ExtraKeys.Cover].Should().Be(own);
        vm.Rows[2].Cover.Value.Should().Be(own);
        vm.Project.Disc.Cover.Should().BeNull();
    }

    [Fact]
    public async Task Pick_Cancelled_ChangesNothing()
    {
        var vm = Create();

        var r = await vm.PickAlbumCoverAsync(new FakePicker(null));

        r.Should().Be(CoverPickResult.Cancelled);
        vm.Project.Disc.Cover.Should().BeNull();
    }

    [Fact]
    public async Task Pick_MissingOrEmptyFile_ErrorNotSet()
    {
        var vm = Create();

        var missing = await vm.PickAlbumCoverAsync(new FakePicker(Path.Combine(_root, "gone.jpg")));
        var empty = await vm.PickTrackCoverAsync(vm.Rows[0], new FakePicker(File("empty.jpg", [])));

        missing.Applied.Should().BeFalse();
        missing.Error.Should().Contain("gone.jpg");
        empty.Applied.Should().BeFalse();
        empty.Error.Should().NotBeNull();
        vm.Project.Disc.Cover.Should().BeNull();
        vm.Rows[0].HasOwnCover.Should().BeFalse();
    }

    [Fact]
    public async Task Pick_NotJpegPng_IsRejected()
    {
        // Any other file would be embedded as is into every audio file, whatever it holds.
        var vm = Create();
        var gif = File("art.jpg", "GIF89a.."u8.ToArray());

        var r = await vm.PickAlbumCoverAsync(new FakePicker(gif));

        r.Applied.Should().BeFalse();
        r.Error.Should().Contain(Localizer.Instance["CoverNotJpegPng"]);
        vm.Project.Disc.Cover.Should().BeNull();
    }

    [Fact]
    public async Task Pick_LargeImage_SetWithWarning()
    {
        var vm = Create();
        var big = new byte[CoverImage.LargeBytes + 1];
        Jpeg.CopyTo(big, 0);

        var r = await vm.PickAlbumCoverAsync(new FakePicker(File("big.jpg", big)));

        r.Applied.Should().BeTrue();
        r.Warning.Should().Contain("MB");
    }

    [Fact]
    public async Task Pick_WhileLocked_DoesNotAsk()
    {
        var vm = Create();
        vm.IsLocked = true;
        var picker = new FakePicker(File("album.jpg", Jpeg));

        var r = await vm.PickAlbumCoverAsync(picker);

        r.Should().Be(CoverPickResult.Cancelled);
        picker.Titles.Should().BeEmpty();
        vm.Project.Disc.Cover.Should().BeNull();
    }

    // ---------------------------------------------------------------- Save tags to files

    [Fact]
    public void Save_WritesEffectiveCover_OwnElseAlbum_Once()
    {
        var vm = Create();
        var album = File("album.jpg", Jpeg);
        var own = File("own.png", Png);
        vm.Header.SetCover(album);
        vm.Rows[1].SetExtra(ExtraKeys.Cover, own);
        var log = new WriteLog();
        var service = log.Service();

        TagSaveService.Plan(vm.Project).ExtraKeys.Should().Equal(ExtraKeys.Cover);
        service.SaveAll(vm.Project).Saved.Should().Be(3);

        log.CoverOf(vm.Project.Tracks[0].SourcePath).Should().Be(album);
        log.CoverOf(vm.Project.Tracks[1].SourcePath).Should().Be(own);
        log.CoverOf(vm.Project.Tracks[2].SourcePath).Should().Be(album);

        service.SaveAll(vm.Project).Saved.Should().Be(0, "the written cover is the new snapshot");
        log.Calls.Should().HaveCount(3);
    }

    [Fact]
    public void Save_AlbumCoverChanged_RewritesInheritingTracksOnly()
    {
        var vm = Create();
        vm.Header.SetCover(File("album.jpg", Jpeg));
        vm.Rows[1].SetExtra(ExtraKeys.Cover, File("own.png", Png));
        var log = new WriteLog();
        var service = log.Service();
        service.SaveAll(vm.Project);
        log.Calls.Clear();
        var other = File("other.png", Png);

        vm.Header.SetCover(other);
        service.SaveAll(vm.Project).Saved.Should().Be(2);

        log.Calls.Select(c => c.Path).Should().Equal(vm.Project.Tracks[0].SourcePath, vm.Project.Tracks[2].SourcePath);
        log.Calls.Should().OnlyContain(c => c.Extra[ExtraKeys.Cover] == other);
    }

    [Fact]
    public void Save_OtherFieldChangedAfterCoverWritten_DoesNotRewriteCover()
    {
        var vm = Create();
        vm.Header.SetCover(File("album.jpg", Jpeg));
        var log = new WriteLog();
        var service = log.Service();
        service.SaveAll(vm.Project);
        log.Calls.Clear();

        vm.Rows[0].Set(CdTextField.Title, "Renamed");
        service.SaveAll(vm.Project);
        vm.Rows[0].Set(CdTextField.Title, "Renamed again");
        service.SaveAll(vm.Project);

        log.Calls.Should().HaveCount(2).And.OnlyContain(c => !c.Extra.ContainsKey(ExtraKeys.Cover));
    }

    [Fact]
    public void Save_RemovedAlbumCover_RemovesFrontCoverOnce_KeepsOwnCovers()
    {
        var vm = Create();
        var own = File("own.png", Png);
        vm.Rows[2].SetExtra(ExtraKeys.Cover, own);
        var log = new WriteLog();
        var service = log.Service();
        service.SaveAll(vm.Project);
        log.Calls.Clear();

        vm.RemoveAlbumCover();
        service.SaveAll(vm.Project).Saved.Should().Be(2);

        log.CoverOf(vm.Project.Tracks[0].SourcePath).Should().Be("", "\"\" removes the front cover");
        log.CoverOf(vm.Project.Tracks[1].SourcePath).Should().Be("");
        log.Calls.Should().NotContain(c => c.Path == vm.Project.Tracks[2].SourcePath, "its own cover was already written");

        service.SaveAll(vm.Project).Saved.Should().Be(0);
    }

    [Fact]
    public void Save_NoCoverSet_LeavesEmbeddedPictures()
    {
        var vm = Create();
        vm.Rows[0].Set(CdTextField.Title, "Renamed");
        var log = new WriteLog();

        log.Service().SaveAll(vm.Project);

        log.Calls.Single().Extra.Should().NotContainKey(ExtraKeys.Cover);
    }

    [Fact]
    public void Save_CoverImageGone_FailsThatFileWithoutWriting()
    {
        var vm = Create();
        var album = File("album.jpg", Jpeg);
        vm.Header.SetCover(album);
        System.IO.File.Delete(album);
        var log = new WriteLog();

        var result = log.Service().SaveAll(vm.Project);

        log.Calls.Should().BeEmpty();
        result.Failed.Should().HaveCount(3);
        result.Failed[0].Error.Should().Contain("album.jpg");
    }

    [Fact]
    public void Save_CoverNotAnImage_FailsWithoutWriting()
    {
        // A hostile project can name any local file as the cover: it must never be embedded into the audio files.
        var vm = Create();
        var secret = File("secret.txt", "password=hunter2"u8.ToArray());
        vm.Rows[0].SetExtra(ExtraKeys.Cover, secret);
        var log = new WriteLog();

        var result = log.Service().SaveAll(vm.Project);

        log.Calls.Should().BeEmpty();
        result.Failed.Should().ContainSingle().Which.Error.Should().Contain(Localizer.Instance["CoverNotJpegPng"]);
    }

    [Fact]
    public void Plan_ListsCoverFiles_AndTheConfirmationShowsThem()
    {
        var vm = Create();
        var album = File("album.jpg", Jpeg);
        var own = File("own.png", Png);
        vm.Header.SetCover(album);
        vm.Rows[1].SetExtra(ExtraKeys.Cover, own);

        var plan = TagSaveService.Plan(vm.Project);

        plan.CoverFiles.Should().Equal(album, own);
        TagSaveService.DescribeKinds(plan).Should().Contain(album).And.Contain(own);
    }

    [Fact]
    public void Save_RealMp3_WritesAlbumCoverAsId3FrontCover()
    {
        var mp3 = MusicBurner.Tags.Tests.AudioFixtures.CreateMp3(_root, "song.mp3");
        var p = new BurnProject();
        var t = new TrackItem { SourcePath = mp3, SourceFrames = 44100 * 10 };
        t.Own[CdTextField.Title] = "Song";
        p.Tracks.Add(t);
        t.Imported = TagSaveService.Snapshot(p, t);
        p.Disc.Cover = File("album.png", Png);

        new TagSaveService().SaveAll(p).Saved.Should().Be(1);

        var cover = TagReader.Read(mp3).Cover;
        cover.Should().NotBeNull();
        cover!.Data.Should().Equal(Png);
        cover.MimeType.Should().Be("image/png");

        p.Disc.Cover = "";
        new TagSaveService().SaveAll(p).Saved.Should().Be(1);
        TagReader.Read(mp3).Cover.Should().BeNull("removing the album art removes the front cover");
    }

    // ---------------------------------------------------------------- Project and burning

    [Fact]
    public async Task Project_AlbumCover_MakesDirty_AndRoundTrips()
    {
        var importer = new ImportService(new NoProbe(), _ => throw new InvalidDataException("no tags"));
        var tracks = new TrackListViewModel(new BurnProject(), _settings, importer, _ => null);
        var session = new ProjectSession(tracks, _settings, importer);
        session.MarkClean();
        var album = File("album.jpg", Jpeg);

        tracks.Header.SetCover(album);
        session.IsDirty.Should().BeTrue();
        var file = Path.Combine(_root, "p.mbproj");
        session.Save(file);

        var other = new TrackListViewModel(new BurnProject(), _settings, importer, _ => null);
        await new ProjectSession(other, _settings, importer).OpenAsync(file);

        other.Header.Cover.Should().Be(album);
        other.Project.Disc.Cover.Should().Be(album);
    }

    [Fact]
    public void CdText_IgnoresAlbumCover()
    {
        var vm = Create();
        var options = new CdTextOptions(0x09, false);
        var before = CdTextEncoder.Encode(vm.Project, options);

        vm.Header.SetCover(File("album.jpg", Jpeg));
        vm.Rows[0].SetExtra(ExtraKeys.Cover, File("own.png", Png));

        CdTextEncoder.ToLeadInSectors(CdTextEncoder.Encode(vm.Project, options))
            .Should().Equal(CdTextEncoder.ToLeadInSectors(before), "the cover is a file tag only, never burned");
    }

    // ---------------------------------------------------------------- Thumbnail decode guard

    private static byte[] PngOf(uint width, uint height)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), height);
        return b;
    }

    private static byte[] JpegOf(ushort width, ushort height) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0, 4, 0, 0, // APP0, skipped
        0xFF, 0xFF, // fill byte
        0xFF, 0xC2, 0, 11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 0, 0, 0,
        0xFF, 0xD9,
    ];

    [Fact]
    public void TryReadDimensions_ReadsPngAndJpegHeaders()
    {
        CoverImage.TryReadDimensions(PngOf(600, 500), out var w, out var h).Should().BeTrue();
        (w, h).Should().Be((600, 500));
        CoverImage.TryReadDimensions(JpegOf(1200, 900), out w, out h).Should().BeTrue();
        (w, h).Should().Be((1200, 900));
    }

    [Fact]
    public void TryReadDimensions_UnknownOrTruncated_IsFalse()
    {
        CoverImage.TryReadDimensions("GIF89a.."u8, out _, out _).Should().BeFalse();
        CoverImage.TryReadDimensions(Jpeg, out _, out _).Should().BeFalse("no frame header before the end");
        CoverImage.TryReadDimensions(Png, out _, out _).Should().BeFalse("no IHDR");
        CoverImage.TryReadDimensions([0xFF, 0xD8, 0xFF, 0xE0, 0, 0], out _, out _).Should().BeFalse("bad segment length");
    }

    [Fact]
    public void IsSafeToDecode_RejectsHugeOrUnknownImages()
    {
        CoverImage.IsSafeToDecode(PngOf(3000, 3000)).Should().BeTrue();
        CoverImage.IsSafeToDecode(JpegOf(4000, 4000)).Should().BeTrue();
        CoverImage.IsSafeToDecode(PngOf(50_000, 50_000)).Should().BeFalse();
        CoverImage.IsSafeToDecode(PngOf(uint.MaxValue, uint.MaxValue)).Should().BeFalse();
        CoverImage.IsSafeToDecode(PngOf(0, 10)).Should().BeFalse();
        CoverImage.IsSafeToDecode("GIF89a.."u8).Should().BeFalse();
        var big = PngOf(10, 10);
        Array.Resize(ref big, CoverImage.MaxThumbnailBytes + 1);
        CoverImage.IsSafeToDecode(big).Should().BeFalse();
    }

    // ---------------------------------------------------------------- CoverImage.Check

    [Fact]
    public void Check_Jpeg_And_Png_AreFine()
    {
        CoverImage.Check(File("a.jpg", Jpeg)).Should().Be(((string?)null, (string?)null));
        CoverImage.Check(File("a.png", Png)).Should().Be(((string?)null, (string?)null));
    }

    private sealed class NoProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) => new(44100 * 10, "FLAC");
    }
}
