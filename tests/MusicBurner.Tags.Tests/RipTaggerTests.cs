using MusicBurner.Core.Model;
using MusicBurner.Core.Rip;
using TagLib;

namespace MusicBurner.Tags.Tests;

/// <summary>RipTagger: RipTags written through TagWriter to a freshly encoded (here: synthetic, untagged) file.</summary>
public sealed class RipTaggerTests : IDisposable
{
    private const string ReleaseId = "1e477f68-c407-4eae-ad01-518528cedc2c";
    private const string RecordingId = "d6f0a2f5-0f5f-4a4b-9d0f-5b9b2c5f7e11";

    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 9, 8, 7, 0xFF, 0xD9];

    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Cover()
    {
        var p = Path.Combine(_dir.Path, "cover.jpg");
        System.IO.File.WriteAllBytes(p, JpegBytes);
        return p;
    }

    private RipTags Full() => new(
        Title: "Song",
        Artist: "Singer",
        Album: "Record",
        AlbumArtist: "Band",
        Year: "1999",
        Genre: "Rock",
        TrackNumber: 3,
        TrackCount: 12,
        DiscNumber: 2,
        DiscCount: 3,
        CoverPath: Cover(),
        MusicBrainzReleaseId: ReleaseId,
        MusicBrainzRecordingId: RecordingId);

    private void WritesAllFields(string path)
    {
        IRipTagger tagger = new RipTagger();

        tagger.Write(path, Full());

        var tags = TagReader.Read(path);
        tags.CdText[CdTextField.Title].Should().Be("Song");
        tags.CdText[CdTextField.Performer].Should().Be("Singer");
        tags.CdText[CdTextField.Genre].Should().Be("Rock");
        tags.AlbumTitle.Should().Be("Record");
        tags.AlbumArtist.Should().Be("Band");
        tags.Extra[ExtraKeys.Year].Should().Be("1999");
        tags.Cover!.Data.Should().Equal(JpegBytes);
        tags.Cover.MimeType.Should().Be("image/jpeg");

        using var f = TagLib.File.Create(path);
        f.Tag.Track.Should().Be(3);
        f.Tag.TrackCount.Should().Be(12);
        f.Tag.Disc.Should().Be(2);
        f.Tag.DiscCount.Should().Be(3);
        f.Tag.MusicBrainzReleaseId.Should().Be(ReleaseId);
        f.Tag.MusicBrainzTrackId.Should().Be(RecordingId);
    }

    [Fact]
    public void Writes_all_fields_to_flac() => WritesAllFields(AudioFixtures.CreateFlac(_dir.Path));

    [Fact]
    public void Writes_all_fields_to_mp3() => WritesAllFields(AudioFixtures.CreateMp3(_dir.Path));

    [Fact]
    public void Null_disc_number_writes_no_disc()
    {
        var path = AudioFixtures.CreateFlac(_dir.Path);

        new RipTagger().Write(path, Full() with { DiscNumber = null, DiscCount = null });

        using var f = TagLib.File.Create(path);
        f.Tag.Disc.Should().Be(0);
        f.Tag.DiscCount.Should().Be(0);
    }

    [Theory]
    [InlineData("flac")]
    [InlineData("mp3")]
    public void Null_or_empty_optional_values_are_not_written(string ext)
    {
        var path = ext == "flac" ? AudioFixtures.CreateFlac(_dir.Path) : AudioFixtures.CreateMp3(_dir.Path);

        new RipTagger().Write(path, Full() with
        {
            Year = null,
            Genre = "",
            CoverPath = null,
            MusicBrainzReleaseId = null,
            MusicBrainzRecordingId = "",
        });

        var tags = TagReader.Read(path);
        tags.CdText[CdTextField.Title].Should().Be("Song");
        tags.CdText.Should().NotContainKey(CdTextField.Genre);
        tags.Extra.Should().NotContainKey(ExtraKeys.Year);
        tags.Cover.Should().BeNull();
        using var f = TagLib.File.Create(path);
        f.Tag.MusicBrainzReleaseId.Should().BeNull();
        f.Tag.MusicBrainzTrackId.Should().BeNull();
    }
}
