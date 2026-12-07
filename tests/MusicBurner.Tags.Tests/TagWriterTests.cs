using MusicBurner.Core.Model;
using TagLib;
using Id3 = TagLib.Id3v2;

namespace MusicBurner.Tags.Tests;

public sealed class TagWriterTests : IDisposable
{
    private static readonly Dictionary<string, string?> NoExtra = new();

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static Dictionary<CdTextField, string?> AllTrackFields() => new()
    {
        [CdTextField.Title] = "T",
        [CdTextField.Performer] = "P",
        [CdTextField.Songwriter] = "S",
        [CdTextField.Composer] = "C",
        [CdTextField.Arranger] = "A",
        [CdTextField.Isrc] = "USABC2400001",
    };

    private static Dictionary<DiscTagField, string?> AllDiscFields() => new()
    {
        [DiscTagField.AlbumTitle] = "Alb",
        [DiscTagField.AlbumArtist] = "AA",
        [DiscTagField.Upc] = "0724384960650",
        [DiscTagField.Genre] = "Jazz",
    };

    private static void ShouldHaveDiscFields(TrackTags tags)
    {
        tags.AlbumTitle.Should().Be("Alb");
        tags.AlbumArtist.Should().Be("AA");
        tags.Upc.Should().Be("0724384960650");
        tags.CdText[CdTextField.Genre].Should().Be("Jazz");
    }

    private static byte Id3Version(string path)
    {
        using var f = TagLib.File.Create(path);
        return ((Id3.Tag)f.GetTag(TagTypes.Id3v2, false)).Version;
    }

    [Fact]
    public void Write_Id3v23File_StaysV23()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
            tag.Version = 3;
            tag.Title = "old";
            f.Save();
        }

        TagWriter.Write(path, AllTrackFields(), new Dictionary<string, string?> { [ExtraKeys.Year] = "2001" });

        Id3Version(path).Should().Be(3);
        var tags = TagReader.Read(path);
        tags.CdText[CdTextField.Title].Should().Be("T");
        tags.Extra[ExtraKeys.Year].Should().Be("2001");
    }

    [Fact]
    public void Write_Id3v24File_StaysV24()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
            tag.Version = 4;
            tag.Title = "old";
            f.Save();
        }

        TagWriter.Write(path, AllTrackFields(), NoExtra);

        Id3Version(path).Should().Be(4);
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    [InlineData("wav")]
    public void Write_RoundTripsAllTrackFields(string ext)
    {
        var path = ext switch
        {
            "mp3" => AudioFixtures.CreateMp3(_dir.Path),
            "flac" => AudioFixtures.CreateFlac(_dir.Path),
            _ => AudioFixtures.CreateWav(_dir.Path),
        };

        TagWriter.Write(path, AllTrackFields(), NoExtra, AllDiscFields());

        var tags = TagReader.Read(path);
        tags.CdText.Where(kv => kv.Key != CdTextField.Genre).Should().BeEquivalentTo(AllTrackFields());
        ShouldHaveDiscFields(tags);
    }

    [Fact]
    public void Write_Asf_RoundTripsMappedFields()
    {
        var path = AudioFixtures.CreateWma(_dir.Path);
        var fields = AllTrackFields();
        fields.Remove(CdTextField.Arranger); // ASF has no arranger mapping (§7.1)

        TagWriter.Write(path, fields, new Dictionary<string, string?> { [ExtraKeys.Comment] = "c" }, AllDiscFields());

        var tags = TagReader.Read(path);
        tags.CdText.Where(kv => kv.Key != CdTextField.Genre).Should().BeEquivalentTo(fields);
        ShouldHaveDiscFields(tags);
        tags.Extra[ExtraKeys.Comment].Should().Be("c");
    }

    [Fact]
    public void Write_Flac_RoundTripsExtraYear()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        TagWriter.Write(path, new Dictionary<CdTextField, string?>(), new Dictionary<string, string?>
        {
            [ExtraKeys.Year] = "1984",
            [ExtraKeys.Label] = "Sello",
        });

        var extra = TagReader.Read(path).Extra;
        extra[ExtraKeys.Year].Should().Be("1984");
        extra[ExtraKeys.Label].Should().Be("Sello");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Write_Id3_ArrangerUpdatesExistingTiplRole(byte version)
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
            tag.Version = version;
            tag.SetTextFrame("TIPL", "producer", "P", "arranger", "Old");
            f.Save();
        }

        TagWriter.Write(path, new Dictionary<CdTextField, string?> { [CdTextField.Arranger] = "New" }, NoExtra);

        TagReader.Read(path).CdText[CdTextField.Arranger].Should().Be("New");
        using var g = TagLib.File.Create(path);
        var t = (Id3.Tag)g.GetTag(TagTypes.Id3v2, false);
        t.GetTextAsString("TPE4").Should().BeNull();
        if (version == 4)
        {
            Id3.TextInformationFrame.Get(t, "TIPL", false).Text.Should().Equal("producer", "P", "arranger", "New");
        }
    }

    [Fact]
    public void Write_Id3_ArrangerWithoutTiplGoesToTpe4()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);

        TagWriter.Write(path, new Dictionary<CdTextField, string?> { [CdTextField.Arranger] = "Arr" }, NoExtra);

        using var g = TagLib.File.Create(path);
        ((Id3.Tag)g.GetTag(TagTypes.Id3v2, false)).GetTextAsString("TPE4").Should().Be("Arr");
    }

    [Fact]
    public void Write_NullOrEmptyRemovesField_AbsentKeyLeavesUntouched()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);
        TagWriter.Write(path, AllTrackFields(), NoExtra);

        TagWriter.Write(path, new Dictionary<CdTextField, string?>
        {
            [CdTextField.Composer] = null,
            [CdTextField.Songwriter] = "",
        }, NoExtra);

        var cd = TagReader.Read(path).CdText;
        cd.Should().NotContainKey(CdTextField.Composer);
        cd.Should().NotContainKey(CdTextField.Songwriter);
        cd[CdTextField.Title].Should().Be("T");
    }

    [Fact]
    public void Write_DiscOnlyFieldsAreIgnored()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        TagWriter.Write(path, new Dictionary<CdTextField, string?>
        {
            [CdTextField.Message] = "hello",
            [CdTextField.UpcEan] = "123",
        }, NoExtra);

        TagReader.Read(path).CdText.Should().BeEmpty();
    }

    [Fact]
    public void Write_InvalidYear_Throws()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        var act = () => TagWriter.Write(path, new Dictionary<CdTextField, string?>(),
            new Dictionary<string, string?> { [ExtraKeys.Year] = "abc" });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Write_YearUnchanged_DoesNotTruncateFullDate()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            ((TagLib.Ogg.XiphComment)f.GetTag(TagTypes.Xiph, true)).SetField("DATE", "1997-05-12");
            f.Save();
        }

        TagWriter.Write(path, new Dictionary<CdTextField, string?>(), new Dictionary<string, string?> { [ExtraKeys.Year] = "1997" });

        using var g = TagLib.File.Create(path);
        ((TagLib.Ogg.XiphComment)g.GetTag(TagTypes.Xiph, false)).GetFirstField("DATE").Should().Be("1997-05-12");
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    public void Write_TotalsAndMusicBrainzIds_RoundTrip(string ext)
    {
        var path = ext == "mp3" ? AudioFixtures.CreateMp3(_dir.Path) : AudioFixtures.CreateFlac(_dir.Path);

        TagWriter.Write(path, new Dictionary<CdTextField, string?>(), new Dictionary<string, string?>
        {
            [ExtraKeys.TrackNumber] = "3",
            [ExtraKeys.TrackCount] = "12",
            [ExtraKeys.DiscNumber] = "2",
            [ExtraKeys.DiscCount] = "3",
            [ExtraKeys.MusicBrainzReleaseId] = "rel-id",
            [ExtraKeys.MusicBrainzTrackId] = "rec-id",
        });

        using var f = TagLib.File.Create(path);
        f.Tag.Track.Should().Be(3);
        f.Tag.TrackCount.Should().Be(12);
        f.Tag.Disc.Should().Be(2);
        f.Tag.DiscCount.Should().Be(3);
        f.Tag.MusicBrainzReleaseId.Should().Be("rel-id");
        f.Tag.MusicBrainzTrackId.Should().Be("rec-id");
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    public void Write_EmptyTotalsAndMusicBrainzIds_Clear(string ext)
    {
        var path = ext == "mp3" ? AudioFixtures.CreateMp3(_dir.Path) : AudioFixtures.CreateFlac(_dir.Path);
        TagWriter.Write(path, new Dictionary<CdTextField, string?>(), new Dictionary<string, string?>
        {
            [ExtraKeys.TrackNumber] = "3",
            [ExtraKeys.TrackCount] = "12",
            [ExtraKeys.DiscCount] = "3",
            [ExtraKeys.MusicBrainzReleaseId] = "rel-id",
            [ExtraKeys.MusicBrainzTrackId] = "rec-id",
        });

        TagWriter.Write(path, new Dictionary<CdTextField, string?>(), new Dictionary<string, string?>
        {
            [ExtraKeys.TrackCount] = "",
            [ExtraKeys.DiscCount] = null,
            [ExtraKeys.MusicBrainzReleaseId] = "",
            [ExtraKeys.MusicBrainzTrackId] = null,
        });

        using var f = TagLib.File.Create(path);
        f.Tag.Track.Should().Be(3);
        f.Tag.TrackCount.Should().Be(0);
        f.Tag.DiscCount.Should().Be(0);
        f.Tag.MusicBrainzReleaseId.Should().BeNull();
        f.Tag.MusicBrainzTrackId.Should().BeNull();
    }

    [Fact]
    public void Write_InvalidTrackCount_Throws()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        var act = () => TagWriter.Write(path, new Dictionary<CdTextField, string?>(),
            new Dictionary<string, string?> { [ExtraKeys.TrackCount] = "-1" });

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Write_Id3_ClearingArranger_RemovesTiplRoleAndTpe4()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
            tag.Version = 4;
            tag.SetTextFrame("TIPL", "producer", "P", "arranger", "Arr");
            tag.SetTextFrame("TPE4", "Remixer");
            f.Save();
        }

        TagWriter.Write(path, new Dictionary<CdTextField, string?> { [CdTextField.Arranger] = null }, NoExtra);

        TagReader.Read(path).CdText.Should().NotContainKey(CdTextField.Arranger);
        using var g = TagLib.File.Create(path);
        Id3.TextInformationFrame.Get((Id3.Tag)g.GetTag(TagTypes.Id3v2, false), "TIPL", false).Text.Should().Equal("producer", "P");
    }
}