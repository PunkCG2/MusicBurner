using MusicBurner.Core.Model;
using TagLib;
using Id3 = TagLib.Id3v2;

namespace MusicBurner.Tags.Tests;

/// <summary>Disc-level values written to each file's native keys (§11.2).</summary>
public sealed class DiscTagWriteTests : IDisposable
{
    private static readonly Dictionary<CdTextField, string?> NoCdText = new();
    private static readonly Dictionary<string, string?> NoExtra = new();

    private static readonly Dictionary<DiscTagField, string?> Disc = new()
    {
        [DiscTagField.AlbumTitle] = "Alb",
        [DiscTagField.AlbumArtist] = "AA",
        [DiscTagField.Upc] = "5099902894225",
        [DiscTagField.Genre] = "Rock",
    };

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Write_Id3_DiscFields_UseTalbTpe2TxxxBarcodeTcon()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);

        TagWriter.Write(path, NoCdText, NoExtra, Disc);

        using var f = TagLib.File.Create(path);
        var t = (Id3.Tag)f.GetTag(TagTypes.Id3v2, false);
        t.GetTextAsString("TALB").Should().Be("Alb");
        t.GetTextAsString("TPE2").Should().Be("AA");
        Id3.UserTextInformationFrame.Get(t, "BARCODE", false).Text.Should().Equal("5099902894225");
        t.Genres.Should().Equal("Rock");
    }

    [Fact]
    public void Write_Vorbis_DiscFields_UseAlbumAlbumartistBarcodeGenre()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        TagWriter.Write(path, NoCdText, NoExtra, Disc);

        using var f = TagLib.File.Create(path);
        var x = (TagLib.Ogg.XiphComment)f.GetTag(TagTypes.Xiph, false);
        x.GetFirstField("ALBUM").Should().Be("Alb");
        x.GetFirstField("ALBUMARTIST").Should().Be("AA");
        x.GetFirstField("BARCODE").Should().Be("5099902894225");
        x.GetFirstField("GENRE").Should().Be("Rock");
    }

    [Fact]
    public void Write_Asf_DiscFields_UseWmAlbumTitleAlbumArtistBarcodeGenre()
    {
        var path = AudioFixtures.CreateWma(_dir.Path);

        TagWriter.Write(path, NoCdText, NoExtra, Disc);

        using var f = TagLib.File.Create(path);
        var a = (TagLib.Asf.Tag)f.GetTag(TagTypes.Asf, false);
        a.GetDescriptorString("WM/AlbumTitle").Should().Be("Alb");
        a.GetDescriptorString("WM/AlbumArtist").Should().Be("AA");
        a.GetDescriptorString("WM/Barcode").Should().Be("5099902894225");
        a.GetDescriptorString("WM/Genre").Should().Be("Rock");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Write_DiscNullOrEmpty_RemovesAlternativeKeysToo(string? value)
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var x = (TagLib.Ogg.XiphComment)f.GetTag(TagTypes.Xiph, true);
            x.SetField("ALBUM", "Alb");
            x.SetField("UPC", "111");
            f.Save();
        }

        TagWriter.Write(path, NoCdText, NoExtra, new Dictionary<DiscTagField, string?>
        {
            [DiscTagField.Upc] = value,
            [DiscTagField.AlbumTitle] = value,
        });

        var tags = TagReader.Read(path);
        tags.Upc.Should().BeNull();
        tags.AlbumTitle.Should().BeNull();
    }

    [Fact]
    public void Write_DiscAbsentKey_LeavesUntouched()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        TagWriter.Write(path, NoCdText, NoExtra, Disc);

        TagWriter.Write(path, NoCdText, NoExtra, new Dictionary<DiscTagField, string?> { [DiscTagField.AlbumTitle] = "New" });

        var tags = TagReader.Read(path);
        tags.AlbumTitle.Should().Be("New");
        tags.AlbumArtist.Should().Be("AA");
        tags.Upc.Should().Be("5099902894225");
    }

    [Fact]
    public void Write_GenreInTrackDictionary_IsIgnored()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);

        TagWriter.Write(path, new Dictionary<CdTextField, string?> { [CdTextField.Genre] = "Jazz" }, NoExtra);

        TagReader.Read(path).CdText.Should().NotContainKey(CdTextField.Genre);
    }
}
