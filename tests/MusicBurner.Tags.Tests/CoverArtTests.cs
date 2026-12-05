using MusicBurner.Core.Model;
using TagLib;

namespace MusicBurner.Tags.Tests;

/// <summary>Front cover read (TrackTags.Cover) and write (Extra "Cover" = image path), per format.</summary>
public sealed class CoverArtTests : IDisposable
{
    private static readonly Dictionary<CdTextField, string?> NoCdText = new();

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7, 0xFF, 0xD9];

    private string Image(string name, byte[] bytes)
    {
        var p = Path.Combine(_dir.Path, name);
        System.IO.File.WriteAllBytes(p, bytes);
        return p;
    }

    private string Create(string format) => format switch
    {
        "mp3" => AudioFixtures.CreateMp3(_dir.Path),
        "flac" => AudioFixtures.CreateFlac(_dir.Path),
        _ => AudioFixtures.CreateWma(_dir.Path),
    };

    private static Dictionary<string, string?> Cover(string? value) => new() { [ExtraKeys.Cover] = value };

    private static IPicture[] Pictures(string path)
    {
        using var f = TagLib.File.Create(path);
        return f.Tag.Pictures;
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    [InlineData("wma")]
    public void Write_Cover_RoundTrips(string format)
    {
        var path = Create(format);

        TagWriter.Write(path, NoCdText, Cover(Image("front.png", PngBytes)));

        var cover = TagReader.Read(path).Cover;
        cover.Should().NotBeNull();
        cover!.Data.Should().Equal(PngBytes);
        cover.MimeType.Should().Be("image/png");
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    [InlineData("wma")]
    public void Write_Cover_ReplacesFrontKeepsOthers(string format)
    {
        var path = Create(format);
        using (var f = TagLib.File.Create(path))
        {
            var tag = format == "flac" ? f.GetTag(TagTypes.FlacMetadata, true) : f.Tag;
            tag.Pictures =
            [
                new Picture(new ByteVector(JpegBytes)) { Type = PictureType.BackCover, MimeType = "image/jpeg" },
                new Picture(new ByteVector(JpegBytes)) { Type = PictureType.FrontCover, MimeType = "image/jpeg" },
            ];
            f.Save();
        }

        TagWriter.Write(path, NoCdText, Cover(Image("front.png", PngBytes)));

        var pics = Pictures(path);
        pics.Should().HaveCount(2);
        pics.Should().ContainSingle(p => p.Type == PictureType.FrontCover)
            .Which.Data.Data.Should().Equal(PngBytes);
        pics.Should().ContainSingle(p => p.Type == PictureType.BackCover);
        TagReader.Read(path).Cover!.Data.Should().Equal(PngBytes);
    }

    [Theory]
    [InlineData("mp3", null)]
    [InlineData("flac", "")]
    [InlineData("wma", "")]
    public void Write_CoverNullOrEmpty_RemovesFrontOnly(string format, string? value)
    {
        var path = Create(format);
        TagWriter.Write(path, NoCdText, Cover(Image("front.png", PngBytes)));
        using (var f = TagLib.File.Create(path))
        {
            var tag = format == "flac" ? f.GetTag(TagTypes.FlacMetadata, true) : f.Tag;
            tag.Pictures = [.. tag.Pictures, new Picture(new ByteVector(JpegBytes)) { Type = PictureType.BackCover, MimeType = "image/jpeg" }];
            f.Save();
        }

        TagWriter.Write(path, NoCdText, Cover(value));

        var pics = Pictures(path);
        pics.Should().ContainSingle().Which.Type.Should().Be(PictureType.BackCover);
        // No front cover: the reader falls back to the first picture.
        TagReader.Read(path).Cover!.Data.Should().Equal(JpegBytes);
    }

    [Fact]
    public void Write_CoverAbsent_LeavesUntouched()
    {
        var path = Create("mp3");
        TagWriter.Write(path, NoCdText, Cover(Image("front.png", PngBytes)));

        TagWriter.Write(path, new Dictionary<CdTextField, string?> { [CdTextField.Title] = "x" }, new Dictionary<string, string?>());

        TagReader.Read(path).Cover!.Data.Should().Equal(PngBytes);
    }

    [Fact]
    public void Write_CoverMissingImage_ThrowsBeforeTouchingFile()
    {
        var path = Create("mp3");
        var before = System.IO.File.ReadAllBytes(path);

        var act = () => TagWriter.Write(path, NoCdText, Cover(Path.Combine(_dir.Path, "nope.png")));

        act.Should().Throw<FileNotFoundException>();
        System.IO.File.ReadAllBytes(path).Should().Equal(before);
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("flac")]
    [InlineData("wma")]
    public void Write_CoverEmpty_NoPictures_NoErrorAndNoneAdded(string format)
    {
        // "Remove" of the album art is written to every inheriting track, also those without a picture.
        var path = Create(format);

        TagWriter.Write(path, NoCdText, Cover(""));

        Pictures(path).Should().BeEmpty();
        TagReader.Read(path).Cover.Should().BeNull();
    }

    [Fact]
    public void Write_SameCoverToSeveralFiles_EachGetsItsOwnCopy()
    {
        // Album art: one image written as front cover of every track.
        var image = Image("album.jpg", JpegBytes);
        var a = AudioFixtures.CreateMp3(_dir.Path, "a.mp3");
        var b = AudioFixtures.CreateMp3(_dir.Path, "b.mp3");

        TagWriter.Write(a, NoCdText, Cover(image));
        TagWriter.Write(b, NoCdText, Cover(image));

        TagReader.Read(a).Cover!.Data.Should().Equal(JpegBytes);
        TagReader.Read(b).Cover!.MimeType.Should().Be("image/jpeg");
    }

    [Fact]
    public void Read_NoPictures_CoverNull()
    {
        TagReader.Read(Create("flac")).Cover.Should().BeNull();
    }
}
