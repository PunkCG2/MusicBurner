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
        [CdTextField.Genre] = "Jazz",
        [CdTextField.Isrc] = "USABC2400001",
    };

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

        TagWriter.Write(path, AllTrackFields(), NoExtra);

        TagReader.Read(path).CdText.Should().BeEquivalentTo(AllTrackFields());
    }

    [Fact]
    public void Write_Asf_RoundTripsMappedFields()
    {
        var path = AudioFixtures.CreateWma(_dir.Path);
        var fields = AllTrackFields();
        fields.Remove(CdTextField.Arranger); // ASF has no arranger mapping (§7.1)

        TagWriter.Write(path, fields, new Dictionary<string, string?> { [ExtraKeys.Comment] = "c" });

        var tags = TagReader.Read(path);
        tags.CdText.Should().BeEquivalentTo(fields);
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
}
