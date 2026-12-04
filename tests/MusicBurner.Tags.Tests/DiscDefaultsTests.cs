using MusicBurner.Core.Model;

namespace MusicBurner.Tags.Tests;

public class DiscDefaultsTests
{
    private static TrackTags Track(string? artist = null, string? albumArtist = null, string? album = null,
        string? genre = null, string? upc = null)
    {
        var cd = new Dictionary<CdTextField, string>();
        if (artist is not null)
        {
            cd[CdTextField.Performer] = artist;
        }

        if (genre is not null)
        {
            cd[CdTextField.Genre] = genre;
        }

        return new TrackTags(cd, new Dictionary<string, string>(), album, albumArtist, upc, null, null, null);
    }

    [Fact]
    public void DiscDefaults_MostCommonPerformer()
    {
        var d = DiscDefaults.FromTracks(
        [
            Track("a1", albumArtist: "X"),
            Track("a2", albumArtist: "Y"),
            Track("a3", albumArtist: "Y"),
        ]);

        d[CdTextField.Performer].Should().Be("Y");
    }

    [Fact]
    public void DiscDefaults_NoAlbumArtist_UsesCommonArtist()
    {
        var d = DiscDefaults.FromTracks([Track("Band"), Track("Band"), Track("Band")]);

        d[CdTextField.Performer].Should().Be("Band");
    }

    [Fact]
    public void DiscDefaults_NoAlbumArtist_ArtistsDiffer_PerformerNull()
    {
        var d = DiscDefaults.FromTracks([Track("A"), Track("A"), Track("B")]);

        d[CdTextField.Performer].Should().BeNull();
    }

    [Fact]
    public void DiscDefaults_MostCommonTitleGenreAndUpc_TieKeepsFirstSeen()
    {
        var d = DiscDefaults.FromTracks(
        [
            Track(album: "Alb", genre: "Rock", upc: "111"),
            Track(album: "Alb", genre: "Pop", upc: "222"),
            Track(album: "Other", genre: "Pop", upc: "111"),
            Track(genre: "Rock"),
        ]);

        d[CdTextField.Title].Should().Be("Alb");
        d[CdTextField.Genre].Should().Be("Rock");
        d[CdTextField.UpcEan].Should().Be("111");
    }

    [Fact]
    public void DiscDefaults_Empty_AllNull()
    {
        var d = DiscDefaults.FromTracks([]);

        d[CdTextField.Title].Should().BeNull();
        d[CdTextField.Performer].Should().BeNull();
    }
}
