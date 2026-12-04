using System.Globalization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;

namespace MusicBurner.App.Tests;

public sealed class TrackListViewModelTests
{
    private readonly AppSettings _settings = new(CultureInfo.InvariantCulture);

    private TrackListViewModel Create(int tracks = 3)
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = "Noches de ruta";
        p.Disc.Values[CdTextField.Performer] = "Los Faros";
        p.Disc.Values[CdTextField.Composer] = "M. Ríos";
        for (var i = 0; i < tracks; i++)
        {
            var t = new TrackItem { SourcePath = $@"C:\m\{i + 1:00}.flac", SourceFrames = 44100L * 200 };
            t.Own[CdTextField.Title] = $"Song {i + 1}";
            p.Tracks.Add(t);
        }

        return new TrackListViewModel(p, _settings);
    }

    [Fact]
    public void EditHeaderComposer_UpdatesInheritedRowsOnly()
    {
        var vm = Create();
        vm.Rows[1].Composer.Value = "J. Paz";

        vm.Header.Composer.Value = "A. Vela";

        vm.Rows[0].Composer.Value.Should().Be("A. Vela");
        vm.Rows[0].IsInherited(CdTextField.Composer).Should().BeTrue();
        vm.Rows[1].Composer.Value.Should().Be("J. Paz");
        vm.Rows[1].IsInherited(CdTextField.Composer).Should().BeFalse();
        vm.Rows[2].Composer.Value.Should().Be("A. Vela");
    }

    [Fact]
    public void EditHeader_NotifiesInheritedCells()
    {
        var vm = Create();
        var raised = new List<string?>();
        vm.Rows[0].Composer.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Header.Composer.Value = "A. Vela";

        raised.Should().Contain(nameof(CellViewModel.Value));
    }

    [Fact]
    public void ClearCell_RevertsToInherited()
    {
        var vm = Create();
        var row = vm.Rows[0];
        row.Performer.Value = "Ana Vela";
        row.IsInherited(CdTextField.Performer).Should().BeFalse();

        row.Performer.Value = "";

        row.Item.Own[CdTextField.Performer].Should().BeNull();
        row.IsInherited(CdTextField.Performer).Should().BeTrue();
        row.Performer.Value.Should().Be("Los Faros");
    }

    [Fact]
    public void CommitInheritedTextUnchanged_KeepsInheriting()
    {
        var vm = Create();
        vm.Rows[0].Performer.Value = "Los Faros";
        vm.Rows[0].IsInherited(CdTextField.Performer).Should().BeTrue();
    }

    [Fact]
    public void FillDown_CopiesFirstSelectedValue_NoLink()
    {
        var vm = Create(4);
        vm.Rows[0].Composer.Value = "J. Paz";
        var sel = new List<TrackRowViewModel> { vm.Rows[2], vm.Rows[0], vm.Rows[1] };

        vm.FillDown(CdTextField.Composer, sel);
        vm.Rows[1].Composer.Value.Should().Be("J. Paz");
        vm.Rows[2].Composer.Value.Should().Be("J. Paz");
        vm.Rows[3].IsInherited(CdTextField.Composer).Should().BeTrue();

        vm.Rows[0].Composer.Value = "Otro";

        vm.Rows[1].Composer.Value.Should().Be("J. Paz");
        vm.Rows[2].Composer.Value.Should().Be("J. Paz");
    }

    [Fact]
    public void ApplyToSelection_SetsOwnValue_EmptyClears()
    {
        var vm = Create();
        var sel = vm.Rows.ToList();

        vm.ApplyToSelection(CdTextField.Arranger, "R. Gil", sel);
        sel.Should().OnlyContain(r => r.Item.Own[CdTextField.Arranger] == "R. Gil");

        vm.ApplyToSelection(CdTextField.Arranger, "", sel);
        sel.Should().OnlyContain(r => r.Item.Own[CdTextField.Arranger] == null);
    }

    [Fact]
    public void CopyAlbumPerformer_SetsOwnValue()
    {
        var vm = Create();
        vm.CopyAlbumPerformer([vm.Rows[0], vm.Rows[2]]);

        vm.Rows[0].Item.Own[CdTextField.Performer].Should().Be("Los Faros");
        vm.Rows[0].IsInherited(CdTextField.Performer).Should().BeFalse();
        vm.Rows[1].IsInherited(CdTextField.Performer).Should().BeTrue();

        vm.Header.Performer.Value = "Otros";
        vm.Rows[0].Performer.Value.Should().Be("Los Faros");
        vm.Rows[1].Performer.Value.Should().Be("Otros");
    }

    [Fact]
    public void Clear_SelectedRowsInheritAgain()
    {
        var vm = Create();
        vm.Rows[0].Composer.Value = "X";
        vm.Rows[1].Composer.Value = "Y";

        vm.Clear(CdTextField.Composer, [vm.Rows[0], vm.Rows[1]]);

        vm.Rows.Should().OnlyContain(r => r.IsInherited(CdTextField.Composer));
    }

    [Fact]
    public void CharsetWarning_NonLatin1_True()
    {
        var vm = Create();
        vm.Rows[0].Title.Value = "東京";
        vm.Rows[1].Title.Value = "Canción";

        vm.Rows[0].HasCharsetWarning(CdTextField.Title).Should().BeTrue();
        vm.Rows[0].Title.HasWarning.Should().BeTrue();
        vm.Rows[1].HasCharsetWarning(CdTextField.Title).Should().BeFalse();
    }

    [Fact]
    public void CharsetWarning_AsciiOnly_FlagsAccents()
    {
        var vm = Create();
        vm.Rows[1].Title.Value = "Canción";
        _settings.AsciiOnly = true;
        vm.RefreshAll();

        vm.Rows[1].HasCharsetWarning(CdTextField.Title).Should().BeTrue();
    }

    [Theory]
    [InlineData("es-abc-24-00012", "ESABC2400012", false)]
    [InlineData("ESABC2400012", "ESABC2400012", false)]
    [InlineData("ES-ABC-24-0001", "ES-ABC-24-0001", true)]
    public void Isrc_NormalizedOrWarned(string typed, string stored, bool warn)
    {
        var vm = Create();
        vm.Rows[0].Isrc.Value = typed;

        vm.Rows[0].Item.Own[CdTextField.Isrc].Should().Be(stored);
        vm.Rows[0].Isrc.HasWarning.Should().Be(warn);
    }

    [Theory]
    [InlineData("8 412345 678905", "8412345678905", false)]
    [InlineData("012345678905", "012345678905", false)]
    [InlineData("12345", "12345", true)]
    public void Upc_NormalizedOrWarned(string typed, string stored, bool warn)
    {
        var vm = Create();
        vm.Header.UpcEan.Value = typed;

        vm.Project.Disc.Values[CdTextField.UpcEan].Should().Be(stored);
        vm.Header.UpcEan.HasWarning.Should().Be(warn);
    }

    [Fact]
    public void Move_ReordersProjectAndRenumbers()
    {
        var vm = Create(4);
        var moved = vm.Rows[0].Item;

        vm.Move(0, 2);

        vm.Project.Tracks[2].Should().BeSameAs(moved);
        vm.Rows[2].Item.Should().BeSameAs(moved);
        vm.Rows.Select(r => r.Number).Should().Equal(1, 2, 3, 4);
        vm.Rows.Select(r => r.Item).Should().Equal(vm.Project.Tracks);
    }

    [Fact]
    public void Remove_DropsTracksAndRenumbers()
    {
        var vm = Create(3);
        vm.Remove([vm.Rows[1]]);

        vm.Project.Tracks.Should().HaveCount(2);
        vm.Rows.Select(r => r.Number).Should().Equal(1, 2);
    }

    [Fact]
    public void Edit_RaisesChanged_AndSummaryFollows()
    {
        var vm = Create(2);
        var changes = 0;
        vm.Changed += (_, _) => changes++;

        vm.Header.Title.Value = "Otro disco";
        vm.ApplyToSelection(CdTextField.Composer, "Z", vm.Rows.ToList());

        changes.Should().Be(2, "a batch raises once");
        var s = vm.Summary;
        s.Album.Should().Be("Otro disco");
        s.Artist.Should().Be("Los Faros");
        s.Tracks.Should().Be(2);
        s.UsedSectors.Should().Be(150 + 225 + (2 * 200 * 75) - 150);
        s.CdTextPercent.Should().BeGreaterThan(0);
    }

    [Fact]
    public void ExtraCell_WritesExtraDictionary()
    {
        var vm = Create();
        vm.Rows[0].Year.Value = "1999";
        vm.Rows[0].Item.Extra["Year"].Should().Be("1999");

        vm.FillDown("Year", vm.Rows.ToList());
        vm.Rows[2].Item.Extra["Year"].Should().Be("1999");

        vm.Rows[0].Year.Value = "";
        vm.Rows[0].Item.Extra.Should().NotContainKey("Year");
    }

    [Fact]
    public void HasInvalidCodes_FollowsIsrcAndUpc()
    {
        var vm = Create();
        vm.HasInvalidCodes.Should().BeFalse();

        vm.Rows[0].Isrc.Value = "bad";
        vm.HasInvalidCodes.Should().BeTrue();
        vm.Rows[0].Isrc.Value = "";
        vm.HasInvalidCodes.Should().BeFalse();

        vm.Header.UpcEan.Value = "123";
        vm.HasInvalidCodes.Should().BeTrue();
    }

    [Fact]
    public async Task ImportAsync_Locked_DoesNothing()
    {
        var vm = new TrackListViewModel(new BurnProject(), _settings, new ImportService(new NeverProbe()));
        vm.IsLocked = true;

        (await vm.ImportAsync([@"C:\nope.flac"])).Should().BeNull();
        vm.Rows.Should().BeEmpty();
    }

    private sealed class NeverProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) => throw new InvalidOperationException("must not probe");
    }

    [Fact]
    public void Summary_DoesNotWriteProject_RefreshAllAppliesInitialSilence()
    {
        var vm = Create(1);
        _settings.InitialSilenceSectors = 0;
        _ = vm.Summary;
        vm.Project.InitialSilenceSectors.Should().Be(225, "reading the summary has no side effects");

        vm.RefreshAll();

        vm.Project.InitialSilenceSectors.Should().Be(0);
        vm.Summary.UsedSectors.Should().Be(200 * 75);
    }

    [Fact]
    public void MessageColumnSpan_FollowsExtra()
    {
        var vm = Create();
        vm.ExtraVisible = false;
        vm.MessageColumnSpan.Should().Be(3);
        vm.ExtraVisible = true;
        vm.MessageColumnSpan.Should().Be(1);
    }

    [Fact]
    public void ExtraVisible_DefaultsFromSettings()
    {
        _settings.ExtraDefault = true;
        Create().ExtraVisible.Should().BeTrue();
    }
}
