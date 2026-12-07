using System.Globalization;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Metadata;
using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using MusicBurner.Optical.Play;
using MusicBurner.Optical.Rip;

namespace MusicBurner.App.Tests;

public sealed class RipViewModelTests : IDisposable
{
    private const string DriveKey = "PIONEER|BD-RW BDR-XD07";
    private const string AppVersion = "9.9-test";

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 14, 3, 9, TimeSpan.Zero);
    private static readonly RipNamingDefaults Defaults = new("Unknown Artist", "Unknown Album", "Track {0}");

    private readonly FakeRipEngine _engine = new();
    private readonly FakeReleaseLookup _lookup = new();
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MusicBurner-RipVmTests-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLanguage = Localizer.Instance.Language;
    private readonly List<string> _diag = [];
    private Func<string, long?> _freeSpace = _ => long.MaxValue;
    private Func<RipJob, string?> _checkDestination = _ => null;
    private int _openScopes;
    private int _scopesTaken;
    private RipViewModel? _vm;

    public RipViewModelTests()
    {
        Localizer.Instance.Language = "en";
        Directory.CreateDirectory(ExeDir);
        _settings.RipFolder = MusicDir;
        _settings.EjectWhenDone = false;
        _engine.NextInfo = new RipDiscInfo(StdToc(), "PIONEER BD-RW BDR-XD07", "1.02", DriveKey);
    }

    private string MusicDir => Path.Combine(_root, "Music");

    private string ExeDir => Path.Combine(_root, "exe");

    private string LogDir => Path.Combine(ExeDir, RipLogFolder.FolderName);

    public void Dispose()
    {
        _vm?.Dispose();
        Localizer.Instance.Language = _previousLanguage;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Audio tracks 1–3 (2:00, 3:41, 1:00).</summary>
    private static DiscToc StdToc() => new(
    [
        new TocTrack(1, 0, true, 9000),
        new TocTrack(2, 9000, true, 25575),
        new TocTrack(3, 25575, true, 30075),
    ], 30075);

    /// <summary>The same audio tracks and a data track 4 (CD-Extra): the last audio track ends 11 400 sectors before it.</summary>
    private static DiscToc ExtraToc() => new(
    [
        new TocTrack(1, 0, true, 9000),
        new TocTrack(2, 9000, true, 25575),
        new TocTrack(3, 25575, true, 30075),
        new TocTrack(4, 41475, false, 50000),
    ], 50000);

    private static MbRelease Release(string id = "rel-1", string title = "MB Album", string artist = "MB Artist",
                                     bool various = false, int discNumber = 1, int discCount = 1) =>
        new(id, title, artist, various, "GB", "1994-05-02", "CD", "Label A", discNumber, discCount, true,
        [
            new MbTrack(1, "MB One", artist, "rec-1"),
            new MbTrack(2, "MB Two", various ? "Guest" : artist, "rec-2"),
            new MbTrack(3, "MB Three", artist, "rec-3"),
        ]);

    private static Dictionary<(CdTextField, int), string> CdText() => new()
    {
        [(CdTextField.Performer, 0)] = "CT Artist",
        [(CdTextField.Title, 0)] = "CT Album",
        [(CdTextField.Genre, 0)] = "Rock",
        [(CdTextField.Title, 1)] = "CT One",
        [(CdTextField.Title, 2)] = "CT Two",
        [(CdTextField.Performer, 2)] = "CT Guest",
        [(CdTextField.Title, 3)] = "CT Three",
    };

    private RipViewModel Create()
    {
        _vm = NoUiContext.Create(() => new RipViewModel(
            _engine, _lookup, _settings, new RipLogFolder(ExeDir, Path.Combine(_root, "appdata")), SuspendMonitor,
            Localizer.Instance, _diag.Add, new FixedTime(Now), p => _freeSpace(p), AppVersion,
            checkDestination: j => _checkDestination(j)));
        return _vm;
    }

    private async Task<RipViewModel> EnteredAsync()
    {
        var vm = Create();
        await vm.EnterAsync();
        return vm;
    }

    private Task<IDisposable> SuspendMonitor()
    {
        _openScopes++;
        _scopesTaken++;
        return Task.FromResult<IDisposable>(new Scope(() => _openScopes--));
    }

    private static RipAlbum AlbumOf(RipViewModel vm) =>
        new(vm.AlbumArtist, vm.Album, vm.Year, vm.Genre, vm.IsCompilation, vm.DiscNumber, vm.DiscCount);

    [Fact]
    public async Task Enter_loads_toc_and_looks_up()
    {
        var scopesAtLoad = -1;
        _engine.OnLoad = () => scopesAtLoad = _openScopes;

        var vm = await EnteredAsync();

        vm.Rows.Select(r => r.Number).Should().Equal(1, 2, 3);
        vm.Rows.Select(r => r.Title).Should().Equal("Track 01", "Track 02", "Track 03");
        vm.Rows.Select(r => r.Length).Should().Equal("02:00", "03:41", "01:00");
        vm.HasAudio.Should().BeTrue();
        vm.DiscState.Should().Be(RipDiscState.Audio);
        vm.CanRip.Should().BeTrue();
        _lookup.Calls.Should().ContainSingle().Which.Should().Be(
            (DiscId.Compute(1, 3, 30075, [0, 9000, 25575]), DiscId.TocQuery(1, 3, 30075, [0, 9000, 25575])));
        scopesAtLoad.Should().Be(1, "the TOC is read with the monitor suspended");
        _openScopes.Should().Be(0, "the monitor polls again once the TOC and the CD-Text are read");
        _engine.CdTextCalls.Should().Be(1);
    }

    [Fact]
    public async Task Cd_extra_disc_id_uses_end_of_last_audio_track()
    {
        _engine.NextInfo = _engine.NextInfo with { Toc = ExtraToc() };

        var vm = await EnteredAsync();

        vm.Rows.Select(r => r.Number).Should().Equal(1, 2, 3, 4);
        vm.Rows[3].IsData.Should().BeTrue();
        vm.Rows[3].Title.Should().Be("Data");
        _lookup.Calls.Should().ContainSingle().Which.DiscId.Should().Be(DiscId.Compute(1, 3, 30075, [0, 9000, 25575]));
    }

    [Fact]
    public async Task Not_audio_and_no_disc_disable_rip()
    {
        _engine.NextInfo = _engine.NextInfo with { Toc = new DiscToc([new TocTrack(1, 0, false, 9000)], 9000) };
        var vm = await EnteredAsync();
        vm.DiscState.Should().Be(RipDiscState.NotAudio);
        vm.HasAudio.Should().BeFalse();
        vm.CanRip.Should().BeFalse();
        _lookup.Calls.Should().BeEmpty();

        _engine.NextInfo = _engine.NextInfo with { Toc = new DiscToc([], 0) };
        await vm.OnMediaChangedAsync();
        vm.DiscState.Should().Be(RipDiscState.NoDisc);
        vm.Rows.Should().BeEmpty();
        vm.CanRip.Should().BeFalse();
        _openScopes.Should().Be(0);
    }

    [Fact]
    public async Task Single_release_fills_header_and_tracks()
    {
        var release = Release();
        _lookup.Next = new LookupResult(LookupStatus.Found, [release]);
        _lookup.Cover = [0xFF, 0xD8, 0xFF, 0xE0];
        var asked = 0;
        var vm = Create();
        vm.PickRelease += _ =>
        {
            asked++;
            return Task.FromResult<ReleasePick?>(ReleasePick.None);
        };

        await vm.EnterAsync();

        asked.Should().Be(0, "a single exact match is applied without asking");
        vm.AlbumArtist.Should().Be("MB Artist");
        vm.Album.Should().Be("MB Album");
        vm.Year.Should().Be("1994");
        vm.IsCompilation.Should().BeFalse();
        vm.DiscNumber.Should().BeNull("a single-disc release has no disc fields");
        vm.DiscCount.Should().BeNull();
        vm.Rows.Select(r => r.Title).Should().Equal("MB One", "MB Two", "MB Three");
        vm.Rows.Select(r => r.Artist).Should().OnlyContain(a => a == "MB Artist");
        vm.NameSource.Should().Be(RipNameSource.MusicBrainz);
        vm.Note.Should().Be(LookupNote.None);
        vm.SelectedRelease.Should().BeSameAs(release);
        vm.MatchCount.Should().Be(1);
        vm.CoverBytes.Should().Equal(0xFF, 0xD8, 0xFF, 0xE0);
        _lookup.CoverRequests.Should().Equal("rel-1");
    }

    [Fact]
    public async Task Several_releases_ask_picker()
    {
        var a = Release("rel-a", "Album A");
        var b = Release("rel-b", "Album B");
        _lookup.Next = new LookupResult(LookupStatus.Found, [a, b]);
        _engine.NextCdText = CdText();
        IReadOnlyList<MbRelease>? offered = null;
        MbRelease? answer = b;
        var vm = Create();
        vm.PickRelease += request =>
        {
            offered = request.Releases;
            return Task.FromResult<ReleasePick?>(new ReleasePick(answer));
        };

        await vm.EnterAsync();

        offered.Should().Equal(a, b);
        vm.SelectedRelease.Should().BeSameAs(b);
        vm.Album.Should().Be("Album B");
        vm.MatchCount.Should().Be(2);
        vm.NameSource.Should().Be(RipNameSource.MusicBrainz);

        // "None": the CD-Text names.
        answer = null;
        await vm.LookUpAgainCommand.ExecuteAsync(null);

        vm.SelectedRelease.Should().BeNull();
        vm.NameSource.Should().Be(RipNameSource.CdText);
        vm.Note.Should().Be(LookupNote.UserNone);
        vm.Album.Should().Be("CT Album");
        vm.Rows[0].Title.Should().Be("CT One");

        // "Change…" from the header picks again among the same releases.
        vm.ChooseReleaseCommand.Execute(a);
        vm.SelectedRelease.Should().BeSameAs(a);
        vm.Album.Should().Be("Album A");
        vm.Note.Should().Be(LookupNote.None);
    }

    [Fact]
    public async Task Suggestions_always_ask_picker()
    {
        var suggestion = Release("rel-s");
        _lookup.Next = new LookupResult(LookupStatus.Suggestions, [suggestion]);
        var offered = new List<ReleasePickRequest>();
        var vm = Create();
        vm.PickRelease += request =>
        {
            offered.Add(request);
            return Task.FromResult<ReleasePick?>(null); // Cancel: as "None"
        };

        await vm.EnterAsync();

        var asked = offered.Should().ContainSingle().Subject;
        asked.Releases.Should().Equal(suggestion);
        asked.AreSuggestions.Should().BeTrue();
        asked.Current.Should().BeNull();
        asked.InitialIndex.Should().Be(1, "approximate matches preselect \"None\"");
        vm.SelectedRelease.Should().BeNull("a TOC suggestion is never applied on its own");
        vm.Album.Should().BeEmpty();
        vm.Note.Should().Be(LookupNote.UserNone);
        _lookup.CoverRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task No_match_fills_from_cdtext()
    {
        _lookup.Next = new LookupResult(LookupStatus.NoMatch, []);
        _engine.NextCdText = CdText();

        var vm = await EnteredAsync();

        vm.AlbumArtist.Should().Be("CT Artist");
        vm.Album.Should().Be("CT Album");
        vm.Genre.Should().Be("Rock");
        vm.Rows.Select(r => r.Title).Should().Equal("CT One", "CT Two", "CT Three");
        vm.Rows.Select(r => r.Artist).Should().Equal("", "CT Guest", "");
        vm.NameSource.Should().Be(RipNameSource.CdText);
        vm.Note.Should().Be(LookupNote.NoMatch);
    }

    [Fact]
    public async Task Offline_fills_from_cdtext()
    {
        _lookup.Next = new LookupResult(LookupStatus.Offline, []);
        _engine.NextCdText = CdText();

        var vm = await EnteredAsync();

        vm.Album.Should().Be("CT Album");
        vm.Rows[2].Title.Should().Be("CT Three");
        vm.NameSource.Should().Be(RipNameSource.CdText);
        vm.Note.Should().Be(LookupNote.Offline);
    }

    [Fact]
    public async Task Busy_fills_from_cdtext_and_says_busy_not_offline()
    {
        _lookup.Next = new LookupResult(LookupStatus.Busy, []);
        _engine.NextCdText = CdText();

        var vm = await EnteredAsync();

        vm.NameSource.Should().Be(RipNameSource.CdText);
        vm.Note.Should().Be(LookupNote.Busy);
        vm.SourceLabel.Should().Be(Localizer.Instance["RipSourceBusy"] + " · " + Localizer.Instance["RipSourceCdText"]);
        _diag.Should().Contain(m => m.Contains("MusicBrainz", StringComparison.Ordinal) && m.Contains("Busy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Lookup_disabled_does_not_ask_musicbrainz()
    {
        _settings.MusicBrainzLookup = false;
        _engine.NextCdText = CdText();

        var vm = await EnteredAsync();

        _lookup.Calls.Should().BeEmpty();
        vm.Note.Should().Be(LookupNote.Disabled);
        vm.NameSource.Should().Be(RipNameSource.CdText);
    }

    [Fact]
    public async Task Late_cdtext_never_overwrites_user_or_musicbrainz()
    {
        // No match, CD-Text late: the user's edits stay, the rest is filled.
        _lookup.Next = new LookupResult(LookupStatus.NoMatch, []);
        var cdText = new TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>();
        _engine.CdTextSource = cdText;
        var vm = await EnteredAsync();
        vm.CanRip.Should().BeFalse("the CD-Text is still being read");
        _openScopes.Should().Be(1, "the CD-Text read keeps the monitor suspended");
        vm.Rows[1].Title.Should().Be("Track 02");

        vm.Rows[1].Title = "My Two";
        vm.Album = "My Album";
        cdText.SetResult(CdText());

        vm.Rows.Select(r => r.Title).Should().Equal("CT One", "My Two", "CT Three");
        vm.Rows[1].Artist.Should().Be("CT Guest", "only the edited field is kept");
        vm.Album.Should().Be("My Album");
        vm.AlbumArtist.Should().Be("CT Artist");
        vm.NameSource.Should().Be(RipNameSource.CdText);
        vm.CanRip.Should().BeTrue();
        _openScopes.Should().Be(0);

        // MusicBrainz first, CD-Text late: no MusicBrainz field changes; only the genre (MusicBrainz has none) is filled.
        vm.Dispose();
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release()]);
        var lateCdText = new TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>();
        _engine.CdTextSource = lateCdText;
        var vm2 = await EnteredAsync();
        vm2.Genre.Should().BeEmpty();
        var before = (vm2.AlbumArtist, vm2.Album, vm2.Year, Titles: string.Join("|", vm2.Rows.Select(r => r.Title + "/" + r.Artist)));

        lateCdText.SetResult(CdText());

        (vm2.AlbumArtist, vm2.Album, vm2.Year, Titles: string.Join("|", vm2.Rows.Select(r => r.Title + "/" + r.Artist)))
            .Should().Be(before);
        vm2.Genre.Should().Be("Rock", "MusicBrainz gives no genre: the CD-Text one is the fallback");
        vm2.NameSource.Should().Be(RipNameSource.MusicBrainz);

        // A genre the user typed is never replaced by the late CD-Text.
        vm2.Dispose();
        var lateAgain = new TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>();
        _engine.CdTextSource = lateAgain;
        var vm3 = await EnteredAsync();
        vm3.Genre = "Britpop";
        lateAgain.SetResult(CdText());
        vm3.Genre.Should().Be("Britpop");
    }

    [Fact]
    public async Task Various_artists_sets_compilation()
    {
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release(artist: "Various Artists", various: true)]);
        var vm = await EnteredAsync();

        vm.IsCompilation.Should().BeTrue();
        vm.Rows[1].Artist.Should().Be("Guest");

        vm.IsCompilation = false;
        await vm.LookUpAgainCommand.ExecuteAsync(null);

        vm.IsCompilation.Should().BeFalse("the user's choice wins over MusicBrainz");
        await vm.RipCommand.ExecuteAsync(null);
        var sep = Path.DirectorySeparatorChar;
        _engine.LastJob!.Tracks[1].Path.Should().EndWith($"{sep}02 - MB Two.flac", "not a compilation: no track artist in the name");

        vm.IsCompilation = true;
        await vm.RipCommand.ExecuteAsync(null);
        _engine.LastJob!.Tracks[1].Path.Should().EndWith($"{sep}02 - Guest - MB Two.flac");
    }

    [Fact]
    public async Task Disc_number_from_release()
    {
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release(discNumber: 2, discCount: 3)]);
        var vm = await EnteredAsync();

        vm.DiscNumber.Should().Be(2);
        vm.DiscCount.Should().Be(3);
        await vm.RipCommand.ExecuteAsync(null);
        var sep = Path.DirectorySeparatorChar;
        _engine.LastJob!.Tracks[0].Path.Should().Contain($"{sep}Disc 2{sep}");
        _engine.LastJob.Tracks[0].Tags.DiscNumber.Should().Be(2);
        _engine.LastJob.Tracks[0].Tags.DiscCount.Should().Be(3);

        // Ruling: with several discs the disc number is required.
        vm.DiscNumber = null;
        vm.CanRip.Should().BeFalse();
        vm.RipBlockedReason.Should().NotBeNullOrEmpty();
        vm.RipCommand.CanExecute(null).Should().BeFalse();
        vm.DiscNumber = 4;
        vm.CanRip.Should().BeFalse("disc 4 of 3 is not valid");
        vm.DiscNumber = 3;
        vm.CanRip.Should().BeTrue();
        vm.RipBlockedReason.Should().BeNull();
    }

    [Fact]
    public async Task Rip_builds_job_with_paths_tags_offset_and_log()
    {
        _settings.ReadOffsets[DriveKey] = 6;
        _settings.RipFormat = RipFormat.Mp3;
        _settings.Mp3Mode = Mp3Mode.Cbr;
        _settings.Mp3CbrKbps = 256;
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release()]);
        byte[] cover = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        _lookup.Cover = cover;
        byte[]? coverDuringRip = null;
        _engine.Rip = (job, _, _) =>
        {
            coverDuringRip = File.ReadAllBytes(job.Tracks[0].Tags.CoverPath!);
            return Task.FromResult(FakeRipEngine.AllMatched(job));
        };
        var vm = await EnteredAsync();
        vm.Genre = "Britpop";

        await vm.RipCommand.ExecuteAsync(null);

        var job = _engine.LastJob!;
        var album = AlbumOf(vm);
        job.Toc.Should().BeSameAs(_engine.NextInfo.Toc);
        job.OffsetSamples.Should().Be(6);
        job.Encode.Should().Be(_settings.Encode);
        job.Tracks.Select(t => t.Track.Number).Should().Equal(1, 2, 3);
        job.Tracks[1].Path.Should().Be(RipNaming.TrackPath(MusicDir, album, new RipTrackName(2, "MB Two", "MB Artist"), ".mp3", Defaults));
        var coverPath = job.Tracks[0].Tags.CoverPath;
        coverPath.Should().NotBeNull();
        job.Tracks.Should().OnlyContain(t => t.Tags.CoverPath == coverPath);
        job.Tracks[1].Tags.Should().Be(new RipTags("MB Two", "MB Artist", "MB Album", "MB Artist", "1994", "Britpop", 2, 3,
                                                   null, null, coverPath, "rel-1", "rec-2"));
        coverDuringRip.Should().Equal(cover);
        File.Exists(coverPath).Should().BeFalse("the temporary cover is deleted after the rip");
        job.LogPath.Should().Be(RipNaming.LogPath(LogDir, Now.DateTime, album, Defaults));
        job.Header.Should().Be(new RipLogHeader(AppVersion, "PIONEER BD-RW BDR-XD07", "1.02",
                                                DiscId.Compute(1, 3, 30075, [0, 9000, 25575]), "MusicBrainz (edited)", "rel-1",
                                                RipNaming.AlbumFolder(MusicDir, album, Defaults)));
    }

    [Fact]
    public async Task Empty_names_use_defaults_and_default_folder_is_music()
    {
        _settings.RipFolder = null;
        var vm = await EnteredAsync();

        vm.Folder.Should().Be(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        vm.Folder = MusicDir;
        _settings.RipFolder.Should().Be(MusicDir);

        await vm.RipCommand.ExecuteAsync(null);

        var t = _engine.LastJob!.Tracks[0];
        var sep = Path.DirectorySeparatorChar;
        t.Path.Should().Be($"{MusicDir}{sep}Unknown Artist{sep}Unknown Album{sep}01 - Track 01.flac");
        t.Tags.Title.Should().Be("Track 01");
        t.Tags.Artist.Should().Be("Unknown Artist");
        t.Tags.Album.Should().Be("Unknown Album");
        t.Tags.CoverPath.Should().BeNull();
        _engine.LastJob.Header.NameSource.Should().Be("None");
    }

    [Fact]
    public async Task Existing_files_ask_once_and_cancel_aborts()
    {
        var vm = await EnteredAsync();
        var album = AlbumOf(vm);
        var one = RipNaming.TrackPath(MusicDir, album, new RipTrackName(1, "Track 01", ""), ".flac", Defaults);
        var two = RipNaming.TrackPath(MusicDir, album, new RipTrackName(2, "Track 02", ""), ".flac", Defaults);
        Directory.CreateDirectory(Path.GetDirectoryName(one)!);
        File.WriteAllText(one, "x");
        File.WriteAllText(two, "x");
        var asked = new List<IReadOnlyList<string>>();
        var answer = false;
        vm.ConfirmOverwrite += files =>
        {
            asked.Add(files);
            return Task.FromResult(answer);
        };

        await vm.RipCommand.ExecuteAsync(null);

        asked.Should().ContainSingle().Which.Should().BeEquivalentTo([one, two]);
        _engine.RipCalls.Should().Be(0);
        vm.IsRipping.Should().BeFalse();

        answer = true;
        await vm.RipCommand.ExecuteAsync(null);
        asked.Should().HaveCount(2);
        _engine.RipCalls.Should().Be(1);
    }

    [Fact]
    public async Task Insufficient_space_blocks_rip()
    {
        _freeSpace = _ => 1000;
        var vm = await EnteredAsync();

        await vm.RipCommand.ExecuteAsync(null);

        _engine.RipCalls.Should().Be(0);
        vm.Message.Should().NotBeNullOrEmpty();
        vm.IsRipping.Should().BeFalse();
        _openScopes.Should().Be(0);
    }

    [Fact]
    public async Task Unwritable_album_folder_blocks_rip_before_any_read()
    {
        _checkDestination = _ => "Access to the path is denied.";
        var vm = await EnteredAsync();

        await vm.RipCommand.ExecuteAsync(null);

        _engine.RipCalls.Should().Be(0, "nothing is read when the files could not be written");
        vm.Message.Should().Contain("Access to the path is denied.");
        vm.IsRipping.Should().BeFalse();
        _openScopes.Should().Be(0);
        _diag.Should().Contain(m => m.Contains("not writable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Progress_updates_rows_and_summary()
    {
        var vm = await EnteredAsync();
        var checkedInRip = false;
        _engine.Rip = (job, progress, _) =>
        {
            vm.IsRipping.Should().BeTrue();
            vm.Rows.Select(r => r.State).Should().OnlyContain(s => s == RipTrackState.Waiting);
            vm.Rows[0].StateText.Should().Be("waiting");
            progress!.Report(new RipProgress(1, RipTrackState.Reading2, 0.62, 0.2, TimeSpan.FromSeconds(90)));
            vm.Rows[0].State.Should().Be(RipTrackState.Reading2);
            vm.Rows[0].StateText.Should().Be("read 2 · 62%");
            vm.CurrentTrack.Should().Be(1);
            vm.DiscFraction.Should().Be(0.2);
            vm.Remaining.Should().Be(TimeSpan.FromSeconds(90));
            progress.Report(new RipProgress(1, RipTrackState.Matched, 1, 0.33, TimeSpan.FromSeconds(60)));
            vm.Rows[0].State.Should().Be(RipTrackState.Matched);
            checkedInRip = true;
            return Task.FromResult(FakeRipEngine.AllMatched(job));
        };

        await vm.RipCommand.ExecuteAsync(null);

        checkedInRip.Should().BeTrue();
        vm.Summary.Should().Be("RIP OK · 3/3");
        vm.Rows.Select(r => r.State).Should().OnlyContain(s => s == RipTrackState.Matched);
        vm.Rows[0].Detail.Should().Be("Reads match");

        _engine.Rip = (job, _, _) => Task.FromResult(new RipResult(RipOutcome.Completed,
        [
            FakeRipEngine.Matched(1),
            new RipTrackResult(2, true, 0, 1, 1, 0, [9100, 9101], 0, 3),
            new RipTrackResult(3, true, 0, 0, 0, 0, [], 0, 0, CacheFlushIncomplete: true),
        ], job.LogPath, null));

        await vm.RipCommand.ExecuteAsync(null);

        vm.Summary.Should().Be("RIP · 1 OK · 2 ⚠");
        vm.Rows.Select(r => r.State).Should().Equal(RipTrackState.Matched, RipTrackState.Suspect, RipTrackState.Suspect);
        vm.Rows[1].Detail.Should().Be("2 sectors differ or are unreadable (1 unreadable)");
        vm.Rows[2].Detail.Should().Be(Localizer.Instance["RipSuspectCacheFlush"]);
    }

    [Fact]
    public async Task Stop_cancels_and_resumes_monitor()
    {
        var vm = await EnteredAsync();
        var scopesDuringRip = -1;
        _engine.Rip = (job, progress, ct) =>
        {
            scopesDuringRip = _openScopes;
            progress!.Report(new RipProgress(2, RipTrackState.Reading1, 0.5, 0.4, null));
            var done = new TaskCompletionSource<RipResult>();
            ct.Register(() => done.TrySetResult(new RipResult(RipOutcome.Cancelled, [FakeRipEngine.Matched(1)],
                                                              job.LogPath, null)));
            return done.Task;
        };

        var rip = vm.RipCommand.ExecuteAsync(null);
        vm.IsRipping.Should().BeTrue();
        scopesDuringRip.Should().Be(1);
        vm.StopCommand.CanExecute(null).Should().BeTrue();

        vm.StopCommand.Execute(null);
        await rip;

        _engine.RipToken.IsCancellationRequested.Should().BeTrue();
        vm.IsRipping.Should().BeFalse();
        _openScopes.Should().Be(0);
        vm.Rows.Select(r => r.State).Should().Equal(RipTrackState.Matched, RipTrackState.Cancelled, RipTrackState.Waiting);
        vm.Summary.Should().Be("RIP CANCELLED");
        vm.CanRip.Should().BeTrue();
        vm.StopCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task Disc_change_reloads()
    {
        _engine.NextCdText = CdText();
        var vm = await EnteredAsync();
        vm.Rows[0].Title = "Edited";
        vm.Album = "Edited album";

        _engine.NextCdText = FakeRipEngine.NoCdText;
        _engine.NextInfo = _engine.NextInfo with
        {
            Toc = new DiscToc([new TocTrack(1, 0, true, 6000), new TocTrack(2, 6000, true, 12000)], 12000),
        };
        await vm.OnMediaChangedAsync();

        vm.Rows.Select(r => r.Title).Should().Equal("Track 01", "Track 02");
        vm.Album.Should().BeEmpty("the edits of the previous disc are discarded");
        vm.NameSource.Should().Be(RipNameSource.None);
        _lookup.Calls.Should().HaveCount(2);
        _lookup.Calls[1].DiscId.Should().Be(DiscId.Compute(1, 2, 12000, [0, 6000]));
    }

    [Fact]
    public async Task Eject_after_rip_when_setting_on()
    {
        var vm = await EnteredAsync();
        await vm.RipCommand.ExecuteAsync(null);
        _engine.EjectCalls.Should().Be(0, "Eject when done is off");

        _settings.EjectWhenDone = true;
        _engine.Rip = (job, _, _) => Task.FromResult(new RipResult(RipOutcome.Cancelled, [], job.LogPath, null));
        await vm.RipCommand.ExecuteAsync(null);
        _engine.EjectCalls.Should().Be(0, "a stopped rip does not eject");

        _engine.Rip = null;
        await vm.RipCommand.ExecuteAsync(null);
        _engine.EjectCalls.Should().Be(1);
    }

    [Fact]
    public async Task Eject_blocked_while_ripping()
    {
        var vm = await EnteredAsync();
        vm.EjectCommand.CanExecute(null).Should().BeTrue();
        _engine.Rip = (job, _, ct) =>
        {
            var done = new TaskCompletionSource<RipResult>();
            ct.Register(() => done.TrySetResult(new RipResult(RipOutcome.Cancelled, [], job.LogPath, null)));
            return done.Task;
        };

        var rip = vm.RipCommand.ExecuteAsync(null);
        vm.EjectCommand.CanExecute(null).Should().BeFalse();
        vm.LookUpAgainCommand.CanExecute(null).Should().BeFalse();

        vm.StopCommand.Execute(null);
        await rip;

        vm.EjectCommand.CanExecute(null).Should().BeTrue();
        await vm.EjectCommand.ExecuteAsync(null);
        _engine.EjectCalls.Should().Be(1);
    }

    [Fact]
    public async Task Disc_lost_shows_no_disc()
    {
        var vm = await EnteredAsync();
        _engine.Rip = (job, _, _) =>
        {
            _engine.NextInfo = _engine.NextInfo with { Toc = new DiscToc([], 0) }; // really gone
            return Task.FromResult(new RipResult(RipOutcome.DiscLost, [FakeRipEngine.Matched(1)], job.LogPath, "not ready"));
        };

        await vm.RipCommand.ExecuteAsync(null);

        _engine.LoadCalls.Should().Be(2, "after a lost disc the drive is read once more");
        vm.Summary.Should().Be("NO DISC");
        vm.IsRipping.Should().BeFalse();
        vm.DiscState.Should().Be(RipDiscState.NoDisc);
        vm.HasAudio.Should().BeFalse();
        vm.CanRip.Should().BeFalse();
        vm.RipCommand.CanExecute(null).Should().BeFalse();
        vm.Rows.Select(r => r.State).Should().Equal(RipTrackState.Matched, RipTrackState.Waiting, RipTrackState.Waiting);
        _openScopes.Should().Be(0);

        // The next disc reported by the monitor loads normally.
        _engine.NextInfo = _engine.NextInfo with { Toc = StdToc() };
        await vm.OnMediaChangedAsync();
        vm.HasAudio.Should().BeTrue();
        vm.CanRip.Should().BeTrue();
        vm.Summary.Should().BeEmpty();
    }

    [Fact]
    public async Task Disc_lost_with_the_disc_still_inside_reloads_it()
    {
        // 06/28 or 06/29 with the disc still in the drive: the monitor sees no change, so the rip reads it again.
        var vm = await EnteredAsync();
        _engine.Rip = (job, _, _) => Task.FromResult(new RipResult(RipOutcome.DiscLost, [], job.LogPath, "medium changed"));

        await vm.RipCommand.ExecuteAsync(null);

        _engine.LoadCalls.Should().Be(2);
        vm.DiscState.Should().Be(RipDiscState.Audio);
        vm.CanRip.Should().BeTrue();
        vm.RipCommand.CanExecute(null).Should().BeTrue();
        _lookup.Calls.Should().HaveCount(2);
        _openScopes.Should().Be(0);
    }

    [Fact]
    public async Task Eject_when_done_keeps_the_rip_result_until_a_new_disc()
    {
        _settings.EjectWhenDone = true;
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release()]);
        var vm = await EnteredAsync();
        _engine.Rip = (job, _, _) => Task.FromResult(new RipResult(RipOutcome.Completed,
        [
            FakeRipEngine.Matched(1),
            new RipTrackResult(2, true, 0, 1, 1, 0, [9100], 0, 1),
            FakeRipEngine.Matched(3),
        ], job.LogPath, null));

        await vm.RipCommand.ExecuteAsync(null);
        _engine.EjectCalls.Should().Be(1);

        // The monitor reports the ejected drive: no disc, but the result of the rip stays on screen.
        _engine.NextInfo = _engine.NextInfo with { Toc = new DiscToc([], 0) };
        await vm.OnMediaChangedAsync();

        vm.DiscState.Should().Be(RipDiscState.NoDisc);
        vm.Rows.Select(r => r.State).Should().Equal(RipTrackState.Matched, RipTrackState.Suspect, RipTrackState.Matched);
        vm.Rows.Select(r => r.Title).Should().Equal("MB One", "MB Two", "MB Three");
        vm.Rows[1].Detail.Should().NotBeEmpty();
        vm.Summary.Should().Be("RIP · 2 OK · 1 ⚠");
        vm.LcdTitleLine.Should().Be("RIP · 2 OK · 1 ⚠");
        vm.CanRip.Should().BeFalse();
        vm.RipCommand.CanExecute(null).Should().BeFalse();
        vm.IsEditable.Should().BeFalse("the kept rows are read-only");

        // A TOC read that fails (drive not ready) keeps it too; so does a language change.
        _engine.LoadError = new IOException("not ready");
        await vm.OnMediaChangedAsync();
        _engine.LoadError = null;
        Localizer.Instance.Language = "es";
        Localizer.Instance.Language = "en";
        vm.Rows.Select(r => r.State).Should().Equal(RipTrackState.Matched, RipTrackState.Suspect, RipTrackState.Matched);
        vm.Rows.Select(r => r.Title).Should().Equal("MB One", "MB Two", "MB Three");
        vm.Summary.Should().Be("RIP · 2 OK · 1 ⚠");

        // A new disc replaces it.
        _lookup.Next = new LookupResult(LookupStatus.NoMatch, []);
        _engine.NextInfo = _engine.NextInfo with
        {
            Toc = new DiscToc([new TocTrack(1, 0, true, 6000), new TocTrack(2, 6000, true, 12000)], 12000),
        };
        await vm.OnMediaChangedAsync();

        vm.Rows.Select(r => r.Title).Should().Equal("Track 01", "Track 02");
        vm.Rows.Should().OnlyContain(r => r.LastResult == null && r.StateText.Length == 0);
        vm.Summary.Should().BeEmpty();
        vm.CanRip.Should().BeTrue();
    }

    [Fact]
    public async Task Leaving_rip_mode_drops_the_kept_result()
    {
        _settings.EjectWhenDone = true;
        var vm = await EnteredAsync();
        await vm.RipCommand.ExecuteAsync(null);
        _engine.NextInfo = _engine.NextInfo with { Toc = new DiscToc([], 0) };
        await vm.OnMediaChangedAsync();
        vm.Rows.Should().HaveCount(3);

        await vm.LeaveAsync();
        await vm.EnterAsync();

        vm.Rows.Should().BeEmpty();
        vm.Summary.Should().BeEmpty();
        vm.DiscState.Should().Be(RipDiscState.NoDisc);
    }

    [Fact]
    public async Task Superseded_cdtext_read_blocks_rip_and_eject_until_it_ends()
    {
        var stale = new TaskCompletionSource<IReadOnlyDictionary<(CdTextField, int), string>>();
        _engine.CdTextSource = stale;
        var vm = await EnteredAsync();
        vm.EjectCommand.CanExecute(null).Should().BeFalse("the CD-Text read uses the drive");

        // The disc is read again; the first CD-Text read cannot be cancelled and still holds the drive.
        _engine.CdTextSource = null;
        await vm.OnMediaChangedAsync();

        vm.IsReadingCdText.Should().BeFalse();
        vm.HasAudio.Should().BeTrue();
        vm.CanRip.Should().BeFalse("the superseded CD-Text read still uses the drive");
        vm.RipCommand.CanExecute(null).Should().BeFalse();
        vm.EjectCommand.CanExecute(null).Should().BeFalse();

        stale.SetResult(CdText());

        vm.CanRip.Should().BeTrue();
        vm.RipCommand.CanExecute(null).Should().BeTrue();
        vm.EjectCommand.CanExecute(null).Should().BeTrue();
        vm.Album.Should().BeEmpty("the superseded read's CD-Text belongs to the previous load");
    }

    [Fact]
    public async Task Manual_lookup_without_result_keeps_applied_release()
    {
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release()]);
        _lookup.Cover = [0xFF, 0xD8, 0xFF];
        var vm = await EnteredAsync();

        foreach (var status in new[] { LookupStatus.Offline, LookupStatus.Busy, LookupStatus.NoMatch })
        {
            _lookup.Next = new LookupResult(status, []);
            await vm.LookUpAgainCommand.ExecuteAsync(null);

            vm.SelectedRelease!.Id.Should().Be("rel-1");
            vm.Album.Should().Be("MB Album");
            vm.Rows[0].Title.Should().Be("MB One");
            vm.CoverBytes.Should().Equal(0xFF, 0xD8, 0xFF);
            vm.MatchCount.Should().Be(1, "the releases of the last successful lookup stay for Change…");
            vm.NameSource.Should().Be(RipNameSource.MusicBrainz);
            vm.Note.Should().Be(status switch
            {
                LookupStatus.Offline => LookupNote.Offline,
                LookupStatus.Busy => LookupNote.Busy,
                _ => LookupNote.NoMatch,
            });
        }
    }

    [Fact]
    public async Task Release_cannot_be_changed_while_the_automatic_picker_is_open()
    {
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release("rel-a"), Release("rel-b")]);
        var picker = new TaskCompletionSource<ReleasePick?>();
        var vm = Create();
        vm.PickRelease += _ => picker.Task;

        var enter = vm.EnterAsync();
        vm.IsLoading.Should().BeTrue();
        vm.ChangeReleaseCommand.CanExecute(null).Should().BeFalse();
        vm.ChooseReleaseCommand.CanExecute(null).Should().BeFalse();

        picker.SetResult(null);
        await enter;
        vm.ChangeReleaseCommand.CanExecute(null).Should().BeTrue();
        vm.ChooseReleaseCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Data_first_mixed_mode_disc_id_keeps_the_data_track()
    {
        // Mixed mode: data track 1, audio 2-3. Controller ruling: a leading data track stays in the Disc ID.
        _engine.NextInfo = _engine.NextInfo with
        {
            Toc = new DiscToc(
            [
                new TocTrack(1, 0, false, 12000),
                new TocTrack(2, 12000, true, 21000),
                new TocTrack(3, 21000, true, 30000),
            ], 30000),
        };

        var vm = await EnteredAsync();

        _lookup.Calls.Should().ContainSingle().Which.Should().Be(
            (DiscId.Compute(1, 3, 30000, [0, 12000, 21000]), DiscId.TocQuery(1, 3, 30000, [0, 12000, 21000])));
        vm.Rows[0].IsData.Should().BeTrue();
        await vm.RipCommand.ExecuteAsync(null);
        _engine.LastJob!.Tracks.Select(t => t.Track.Number).Should().Equal(2, 3);
    }

    [Fact]
    public async Task Change_release_cancel_keeps_the_applied_release()
    {
        var a = Release("rel-a", "Album A");
        var b = Release("rel-b", "Album B");
        _lookup.Next = new LookupResult(LookupStatus.Found, [a, b]);
        _lookup.Cover = [0xFF, 0xD8, 0xFF];
        var requests = new List<ReleasePickRequest>();
        ReleasePick? answer = new(b);
        var vm = Create();
        vm.PickRelease += request =>
        {
            requests.Add(request);
            return Task.FromResult<ReleasePick?>(answer);
        };

        await vm.EnterAsync();
        vm.SelectedRelease.Should().BeSameAs(b);
        requests[0].Current.Should().BeNull();
        requests[0].AreSuggestions.Should().BeFalse();
        requests[0].InitialIndex.Should().Be(0, "exact matches preselect the first edition");

        // Cancel, Esc or the window's X: nothing changes.
        answer = null;
        await vm.ChangeReleaseCommand.ExecuteAsync(null);

        requests[1].Current.Should().BeSameAs(b);
        requests[1].InitialIndex.Should().Be(1, "the applied edition is preselected");
        vm.SelectedRelease.Should().BeSameAs(b);
        vm.Album.Should().Be("Album B");
        vm.CoverBytes.Should().Equal(0xFF, 0xD8, 0xFF);
        vm.NameSource.Should().Be(RipNameSource.MusicBrainz);
        vm.Note.Should().Be(LookupNote.None);

        // The explicit "None" line drops it.
        answer = ReleasePick.None;
        await vm.ChangeReleaseCommand.ExecuteAsync(null);

        vm.SelectedRelease.Should().BeNull();
        vm.CoverBytes.Should().BeNull();
        vm.Note.Should().Be(LookupNote.UserNone);
    }

    [Fact]
    public async Task Data_first_disc_matches_musicbrainz_tracks_by_number()
    {
        // MusicBrainz lists the leading data track as track 1: the audio tracks 2 and 3 get its tracks 2 and 3.
        _engine.NextInfo = _engine.NextInfo with { Toc = DataFirstToc() };
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release() with
        {
            Tracks =
            [
                new MbTrack(1, "[data track]", "MB Artist", "rec-data"),
                new MbTrack(2, "MB Two", "MB Artist", "rec-2"),
                new MbTrack(3, "MB Three", "MB Artist", "rec-3"),
            ],
        }]);
        var vm = await EnteredAsync();

        vm.Rows.Select(r => r.Title).Should().Equal("Data", "MB Two", "MB Three");
        await vm.RipCommand.ExecuteAsync(null);

        var tags = _engine.LastJob!.Tracks.Select(t => t.Tags).ToList();
        tags.Select(t => (t.Title, t.MusicBrainzRecordingId, t.TrackNumber, t.TrackCount)).Should().Equal(
            ("MB Two", "rec-2", 2, 3), ("MB Three", "rec-3", 3, 3));
    }

    [Fact]
    public async Task Musicbrainz_tracks_that_do_not_line_up_match_by_position()
    {
        // MusicBrainz lists only the audio tracks (1, 2): disc tracks 2 and 3 get them in order.
        _engine.NextInfo = _engine.NextInfo with { Toc = DataFirstToc() };
        _lookup.Next = new LookupResult(LookupStatus.Found, [Release() with
        {
            Tracks = [new MbTrack(1, "MB One", "MB Artist", "rec-1"), new MbTrack(2, "MB Two", "MB Artist", "rec-2")],
        }]);
        var vm = await EnteredAsync();

        vm.Rows.Select(r => r.Title).Should().Equal("Data", "MB One", "MB Two");
        await vm.RipCommand.ExecuteAsync(null);

        var tags = _engine.LastJob!.Tracks.Select(t => t.Tags).ToList();
        tags.Select(t => (t.Title, t.MusicBrainzRecordingId, t.TrackNumber, t.TrackCount)).Should().Equal(
            ("MB One", "rec-1", 2, 3), ("MB Two", "rec-2", 3, 3));
    }

    [Fact]
    public async Task Apply_options_raises_the_rip_bar()
    {
        var vm = await EnteredAsync();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var other = Path.Combine(_root, "Other");

        // Changed in Options while in Rip mode.
        _settings.RipFormat = RipFormat.Mp3;
        _settings.Mp3Mode = Mp3Mode.Cbr;
        _settings.Mp3CbrKbps = 192;
        _settings.RipFolder = other;
        vm.ApplyOptions();

        raised.Should().Contain(string.Empty);
        vm.IsMp3.Should().BeTrue();
        vm.Folder.Should().Be(other);
        vm.QualityChoices.Should().OnlyContain(c => c.Value.Format == RipFormat.Mp3);
        vm.SelectedQuality!.Value.Should().Be(new RipQuality(RipFormat.Mp3, Mp3Mode.Cbr, 192));
    }

    [Fact]
    public async Task Switching_format_keeps_each_formats_quality_and_its_own_list()
    {
        var vm = await EnteredAsync();
        var flacList = vm.FlacQualityChoices;
        var mp3List = vm.Mp3QualityChoices;
        vm.SelectedFlacQuality = flacList.Single(c => c.Value.Value == 6);

        vm.IsMp3 = true;
        vm.SelectedMp3Quality!.Value.Should().Be(new RipQuality(RipFormat.Mp3, Mp3Mode.Cbr, 192), "the default");
        vm.SelectedMp3Quality = mp3List.Single(c => c.Value is { Mode: Mp3Mode.Vbr, Value: 2 });

        vm.IsFlac = true;
        vm.SelectedQuality!.Value.Should().Be(new RipQuality(RipFormat.Flac, Mp3Mode.Vbr, 6));
        vm.IsMp3 = true;
        vm.SelectedQuality!.Value.Should().Be(new RipQuality(RipFormat.Mp3, Mp3Mode.Vbr, 2));

        vm.FlacQualityChoices.Should().BeSameAs(flacList, "a swapped list loses its selection in the view");
        vm.Mp3QualityChoices.Should().BeSameAs(mp3List);
    }

    [Fact]
    public async Task A_cleared_selection_does_not_change_the_saved_quality()
    {
        var vm = await EnteredAsync();
        vm.SelectedFlacQuality = null;
        vm.SelectedMp3Quality = null;

        _settings.FlacLevel.Should().Be(4);
        _settings.Mp3CbrKbps.Should().Be(192);
        _settings.Mp3Mode.Should().Be(Mp3Mode.Cbr);
    }

    [Fact]
    public async Task Temp_volume_without_room_for_a_track_blocks_rip()
    {
        // The rip folder is on another volume than %TEMP%, which has no room for the PCM of the longest track.
        _settings.RipFolder = OperatingSystem.IsWindows() ? @"Z:\Music" : "/mnt/other/Music";
        var temp = Path.GetTempPath();
        var longestPcm = 16575L * 2352;
        _freeSpace = p => p == temp ? longestPcm - 1 : long.MaxValue;
        var vm = await EnteredAsync();

        await vm.RipCommand.ExecuteAsync(null);

        _engine.RipCalls.Should().Be(0);
        vm.Message.Should().Contain(temp);

        _freeSpace = p => p == temp ? longestPcm : long.MaxValue;
        await vm.RipCommand.ExecuteAsync(null);
        _engine.RipCalls.Should().Be(1);
    }

    [Fact]
    public async Task Same_volume_space_check_includes_the_temporary_pcm()
    {
        // The rip folder is on the %TEMP% volume (the test root is under %TEMP%): files and temporary PCM add up.
        var encoded = _settings.Encode.EstimateBytes(30075);
        var longestPcm = 16575L * 2352;
        _freeSpace = _ => encoded + longestPcm - 1;
        var vm = await EnteredAsync();

        await vm.RipCommand.ExecuteAsync(null);
        _engine.RipCalls.Should().Be(0);
        vm.Message.Should().NotBeNullOrEmpty();

        _freeSpace = _ => encoded + longestPcm;
        await vm.RipCommand.ExecuteAsync(null);
        _engine.RipCalls.Should().Be(1);
    }

    private static DiscToc DataFirstToc() => new(
    [
        new TocTrack(1, 0, false, 12000),
        new TocTrack(2, 12000, true, 21000),
        new TocTrack(3, 21000, true, 30000),
    ], 30000);

    [Fact]
    public async Task Pick_cover_sets_and_removes_image()
    {
        var vm = await EnteredAsync();
        var file = Path.Combine(_root, "cover.png");
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0];
        File.WriteAllBytes(file, png);
        vm.PickCoverFile += () => Task.FromResult<string?>(file);

        await vm.PickCoverCommand.ExecuteAsync(null);
        vm.CoverBytes.Should().Equal(png);

        vm.RemoveCoverCommand.Execute(null);
        vm.CoverBytes.Should().BeNull();
    }

    [Fact]
    public async Task Leave_cancels_rip_and_releases_monitor()
    {
        var vm = await EnteredAsync();
        _engine.Rip = (job, _, ct) =>
        {
            var done = new TaskCompletionSource<RipResult>();
            ct.Register(() => done.TrySetResult(new RipResult(RipOutcome.Cancelled, [], job.LogPath, null)));
            return done.Task;
        };
        var rip = vm.RipCommand.ExecuteAsync(null);

        await vm.LeaveAsync();
        await rip;

        vm.IsRipping.Should().BeFalse();
        _openScopes.Should().Be(0);
    }

    private sealed class Scope(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose()
        {
            _dispose?.Invoke();
            _dispose = null;
        }
    }

    /// <summary>A clock stopped at <paramref name="now"/>, in UTC as local time.</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
