using MusicBurner.Core.Model;
using TagLib;
using Id3 = TagLib.Id3v2;

namespace MusicBurner.Tags.Tests;

/// <summary>One case per row of the §7.1 mapping table and per format.</summary>
public sealed class TagReaderTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    // ---------- ID3v2 ----------

    private string Id3File(Action<Id3.Tag> seed, byte version = 4)
    {
        var path = AudioFixtures.CreateMp3(_dir.Path, Guid.NewGuid().ToString("N") + ".mp3");
        using var f = TagLib.File.Create(path);
        var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
        tag.Version = version;
        seed(tag);
        f.Save();
        return path;
    }

    [Theory]
    [InlineData("TIT2", CdTextField.Title)]
    [InlineData("TPE1", CdTextField.Performer)]
    [InlineData("TEXT", CdTextField.Songwriter)]
    [InlineData("TCOM", CdTextField.Composer)]
    [InlineData("TPE4", CdTextField.Arranger)]
    [InlineData("TCON", CdTextField.Genre)]
    [InlineData("TSRC", CdTextField.Isrc)]
    public void Read_Id3_MapsTrackFrame(string frame, CdTextField field)
    {
        var path = Id3File(t => t.SetTextFrame(frame, "Value-" + frame));

        TagReader.Read(path).CdText.Should().ContainKey(field).WhoseValue.Should().Be("Value-" + frame);
    }

    [Fact]
    public void Read_Id3_MapsTalbToAlbumTitle()
    {
        var path = Id3File(t => t.SetTextFrame("TALB", "The Album"));

        TagReader.Read(path).AlbumTitle.Should().Be("The Album");
    }

    [Fact]
    public void Read_Id3_MapsTpe2ToAlbumArtist()
    {
        var path = Id3File(t => t.SetTextFrame("TPE2", "Album Artist"));

        TagReader.Read(path).AlbumArtist.Should().Be("Album Artist");
    }

    [Fact]
    public void Read_Id3_ArrangerFromTiplRoleWinsOverTpe4()
    {
        var path = Id3File(t =>
        {
            t.SetTextFrame("TIPL", "producer", "P", "arranger", "Arr");
            t.SetTextFrame("TPE4", "Remixer");
        });

        TagReader.Read(path).CdText[CdTextField.Arranger].Should().Be("Arr");
    }

    [Fact]
    public void Read_Id3_NumericGenreResolvesToName()
    {
        var path = Id3File(t => t.SetTextFrame("TCON", "(17)"), version: 3);

        TagReader.Read(path).CdText[CdTextField.Genre].Should().Be("Rock");
    }

    [Fact]
    public void Read_Id3_BarcodeToUpcAndReplayGain()
    {
        var path = Id3File(t =>
        {
            t.SetUserTextAsString("BARCODE", "0724384960650", false);
            t.ReplayGainTrackGain = -6.5;
            t.ReplayGainAlbumGain = -7.25;
            t.ReplayGainTrackPeak = 0.98;
        });

        var tags = TagReader.Read(path);

        tags.Upc.Should().Be("0724384960650");
        tags.RgTrackGain.Should().BeApproximately(-6.5, 0.01);
        tags.RgAlbumGain.Should().BeApproximately(-7.25, 0.01);
        tags.RgTrackPeak.Should().BeApproximately(0.98, 0.0001);
    }

    [Fact]
    public void Read_Id3_ExtraFields()
    {
        var path = Id3File(t =>
        {
            t.Year = 1997;
            t.Comment = "Remastered";
            t.SetTextFrame("TPUB", "Label X");
            t.Track = 3;
            t.Disc = 1;
        });

        var extra = TagReader.Read(path).Extra;

        extra[ExtraKeys.Year].Should().Be("1997");
        extra[ExtraKeys.Comment].Should().Be("Remastered");
        extra[ExtraKeys.Label].Should().Be("Label X");
        extra[ExtraKeys.TrackNumber].Should().Be("3");
        extra[ExtraKeys.DiscNumber].Should().Be("1");
    }

    [Fact]
    public void Read_UntaggedMp3_ReturnsEmpty()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);

        var tags = TagReader.Read(path);

        tags.CdText.Should().BeEmpty();
        tags.AlbumTitle.Should().BeNull();
        tags.RgTrackGain.Should().BeNull();
    }

    // ---------- Vorbis (FLAC) ----------

    private string FlacFile(Action<TagLib.Ogg.XiphComment> seed)
    {
        var path = AudioFixtures.CreateFlac(_dir.Path, Guid.NewGuid().ToString("N") + ".flac");
        using var f = TagLib.File.Create(path);
        seed((TagLib.Ogg.XiphComment)f.GetTag(TagTypes.Xiph, true));
        f.Save();
        return path;
    }

    [Theory]
    [InlineData("TITLE", CdTextField.Title)]
    [InlineData("ARTIST", CdTextField.Performer)]
    [InlineData("LYRICIST", CdTextField.Songwriter)]
    [InlineData("COMPOSER", CdTextField.Composer)]
    [InlineData("ARRANGER", CdTextField.Arranger)]
    [InlineData("GENRE", CdTextField.Genre)]
    [InlineData("ISRC", CdTextField.Isrc)]
    public void Read_Vorbis_MapsTrackField(string key, CdTextField field)
    {
        var path = FlacFile(x => x.SetField(key, "Value-" + key));

        TagReader.Read(path).CdText[field].Should().Be("Value-" + key);
    }

    [Fact]
    public void Read_Vorbis_MapsLyricist()
    {
        var path = FlacFile(x => x.SetField("LYRICIST", "Bernie Taupin"));

        TagReader.Read(path).CdText[CdTextField.Songwriter].Should().Be("Bernie Taupin");
    }

    [Fact]
    public void Read_Vorbis_MapsAlbumAndAlbumArtistAndUpc()
    {
        var path = FlacFile(x =>
        {
            x.SetField("ALBUM", "Alb");
            x.SetField("ALBUMARTIST", "AA");
            x.SetField("BARCODE", "5099902894225");
            x.SetField("REPLAYGAIN_TRACK_GAIN", "-3.10 dB");
        });

        var tags = TagReader.Read(path);

        tags.AlbumTitle.Should().Be("Alb");
        tags.AlbumArtist.Should().Be("AA");
        tags.Upc.Should().Be("5099902894225");
        tags.RgTrackGain.Should().BeApproximately(-3.10, 0.001);
    }

    [Fact]
    public void Read_Vorbis_MultipleValuesAreJoined()
    {
        var path = FlacFile(x => x.SetField("ARTIST", "A", "B"));

        TagReader.Read(path).CdText[CdTextField.Performer].Should().Be("A; B");
    }

    // ---------- ASF (WMA) ----------

    private string WmaFile(Action<TagLib.Asf.Tag> seed)
    {
        var path = AudioFixtures.CreateWma(_dir.Path, Guid.NewGuid().ToString("N") + ".wma");
        using var f = TagLib.File.Create(path);
        seed((TagLib.Asf.Tag)f.GetTag(TagTypes.Asf, true));
        f.Save();
        return path;
    }

    [Theory]
    [InlineData("WM/Writer", CdTextField.Songwriter)]
    [InlineData("WM/Composer", CdTextField.Composer)]
    [InlineData("WM/Genre", CdTextField.Genre)]
    [InlineData("WM/ISRC", CdTextField.Isrc)]
    public void Read_Asf_MapsDescriptor(string key, CdTextField field)
    {
        var path = WmaFile(t => t.SetDescriptorString("Value-" + key, key));

        TagReader.Read(path).CdText[field].Should().Be("Value-" + key);
    }

    [Fact]
    public void Read_Asf_MapsWmComposer()
    {
        var path = WmaFile(t => t.SetDescriptorString("Mozart", "WM/Composer"));

        TagReader.Read(path).CdText[CdTextField.Composer].Should().Be("Mozart");
    }

    [Fact]
    public void Read_Asf_MapsTitleAuthorAlbumAndAlbumArtist()
    {
        var path = WmaFile(t =>
        {
            t.Title = "Song";
            t.Performers = ["Singer"];
            t.SetDescriptorString("Alb", "WM/AlbumTitle");
            t.SetDescriptorString("AA", "WM/AlbumArtist");
        });

        var tags = TagReader.Read(path);

        tags.CdText[CdTextField.Title].Should().Be("Song");
        tags.CdText[CdTextField.Performer].Should().Be("Singer");
        tags.AlbumTitle.Should().Be("Alb");
        tags.AlbumArtist.Should().Be("AA");
    }

    [Fact]
    public void Read_Asf_HasNoArranger()
    {
        var path = WmaFile(t => t.SetDescriptorString("X", "ARRANGER"));

        TagReader.Read(path).CdText.Should().NotContainKey(CdTextField.Arranger);
    }

    // ---------- WAV ----------

    [Fact]
    public void Read_Wav_UsesId3Mapping()
    {
        var path = AudioFixtures.CreateWav(_dir.Path);
        using (var f = TagLib.File.Create(path))
        {
            var tag = (Id3.Tag)f.GetTag(TagTypes.Id3v2, true);
            tag.SetTextFrame("TIT2", "Wave Title");
            tag.SetTextFrame("TCOM", "Wave Composer");
            f.Save();
        }

        var tags = TagReader.Read(path);

        tags.CdText[CdTextField.Title].Should().Be("Wave Title");
        tags.CdText[CdTextField.Composer].Should().Be("Wave Composer");
    }

    // ---------- Fallback to TagLib#'s generic tag ----------

    [Fact]
    public void Read_Id3v1OnlyMp3_FallsBackToGenericTag()
    {
        var path = AudioFixtures.CreateMp3(_dir.Path);
        // Hand-written ID3v1 block (TagLib# would also add an ID3v2 tag on save).
        var v1 = new byte[128];
        void Put(int offset, string s) => System.Text.Encoding.Latin1.GetBytes(s).CopyTo(v1, offset);
        Put(0, "TAG");
        Put(3, "Old Title");
        Put(33, "Old Artist");
        Put(63, "Old Album");
        Put(93, "1985");
        v1[127] = 17; // Rock
        using (var s = System.IO.File.Open(path, FileMode.Append))
        {
            s.Write(v1);
        }

        using (var check = TagLib.File.Create(path))
        {
            check.TagTypesOnDisk.Should().Be(TagTypes.Id3v1);
        }

        var tags = TagReader.Read(path);

        tags.CdText[CdTextField.Title].Should().Be("Old Title");
        tags.CdText[CdTextField.Performer].Should().Be("Old Artist");
        tags.CdText[CdTextField.Genre].Should().Be("Rock");
        tags.AlbumTitle.Should().Be("Old Album");
        tags.Extra[ExtraKeys.Year].Should().Be("1985");
    }
}