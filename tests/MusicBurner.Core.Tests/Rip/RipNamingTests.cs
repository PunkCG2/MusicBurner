using MusicBurner.Core.Rip;

namespace MusicBurner.Core.Tests.Rip;

public class RipNamingTests
{
    // RipNaming joins with Path.DirectorySeparatorChar: on Windows these are the literal
    // paths of the brief (D:\M\Artist\...); on Linux the same strings with '/' joins.
    private static readonly char S = Path.DirectorySeparatorChar;
    private static readonly RipNamingDefaults D = new("Unknown Artist", "Unknown Album", "Track {0}");

    private static RipAlbum Album(string artist = "Artist", string album = "Album", bool compilation = false,
        int? discNumber = null, int? discCount = null)
        => new(artist, album, null, null, compilation, discNumber, discCount);

    private static readonly RipTrackName Song = new(3, "Song", "Artist");

    [Fact]
    public void Album_path()
    {
        RipNaming.TrackPath(@"D:\M", Album(), Song, "flac", D)
            .Should().Be($@"D:\M{S}Artist{S}Album{S}03 - Song.flac");
    }

    [Fact]
    public void Compilation_path()
    {
        RipNaming.TrackPath(@"D:\M", Album(artist: "Someone", compilation: true), Song, "mp3", D)
            .Should().Be($@"D:\M{S}Various Artists{S}Album{S}03 - Artist - Song.mp3");
    }

    [Fact]
    public void Extension_may_have_leading_dot_and_base_trailing_separator()
    {
        RipNaming.TrackPath($@"D:\M{S}", Album(), Song, ".flac", D)
            .Should().Be($@"D:\M{S}Artist{S}Album{S}03 - Song.flac");
    }

    [Fact]
    public void Multi_disc_adds_subfolder()
    {
        var album = Album(discNumber: 2, discCount: 3);
        RipNaming.AlbumFolder(@"D:\M", album, D).Should().Be($@"D:\M{S}Artist{S}Album{S}Disc 2");
        RipNaming.TrackPath(@"D:\M", album, Song, "flac", D)
            .Should().Be($@"D:\M{S}Artist{S}Album{S}Disc 2{S}03 - Song.flac");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public void Single_disc_has_no_subfolder(int? discCount)
    {
        var album = Album(discNumber: 1, discCount: discCount);
        RipNaming.AlbumFolder(@"D:\M", album, D).Should().Be($@"D:\M{S}Artist{S}Album");
        RipNaming.TrackPath(@"D:\M", album, Song, "flac", D)
            .Should().Be($@"D:\M{S}Artist{S}Album{S}03 - Song.flac");
    }

    [Fact]
    public void Empty_values_use_defaults()
    {
        RipNaming.TrackPath(@"D:\M", Album(artist: "", album: "  "), new RipTrackName(7, "", ""), "flac", D)
            .Should().Be($@"D:\M{S}Unknown Artist{S}Unknown Album{S}07 - Track 07.flac");

        RipNaming.TrackPath(@"D:\M", Album(compilation: true), new RipTrackName(7, " ", " "), "mp3", D)
            .Should().Be($@"D:\M{S}Various Artists{S}Album{S}07 - Unknown Artist - Track 07.mp3");
    }

    [Fact]
    public void Sanitize_replaces_invalid_and_reserved()
    {
        RipNaming.Sanitize("a/b:c*?").Should().Be("a_b_c__");
        RipNaming.Sanitize("x\\y\"z<w>v|u").Should().Be("x_y_z_w_v_u");
        RipNaming.Sanitize("CON").Should().Be("CON_");
        RipNaming.Sanitize("nul").Should().Be("nul_");
        RipNaming.Sanitize("COM1").Should().Be("COM1_");
        RipNaming.Sanitize("LPT9.txt").Should().Be("LPT9_.txt");
        RipNaming.Sanitize("CONSOLE").Should().Be("CONSOLE");
        RipNaming.Sanitize("name. ").Should().Be("name");
        RipNaming.Sanitize("a\u0001b\tc\u007F").Should().Be("a_b_c_");
        RipNaming.Sanitize("...").Should().Be("_");
        RipNaming.Sanitize("").Should().Be("_");
    }

    [Fact]
    public void Path_never_escapes_base()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "rip-base");
        var path = RipNaming.TrackPath(baseDir, Album(artist: "..", album: "..\\x"), new RipTrackName(1, "../..", ".."), "flac", D);
        Path.GetFullPath(path).Should().StartWith(Path.GetFullPath(baseDir) + S);

        var compilation = RipNaming.TrackPath(baseDir, Album(album: "..", compilation: true, discNumber: 2, discCount: 2),
            new RipTrackName(1, "..", "../../x"), "flac", D);
        Path.GetFullPath(compilation).Should().StartWith(Path.GetFullPath(baseDir) + S);
    }

    [Fact]
    public void Long_names_fit_max_path()
    {
        var longText = new string('a', 300);
        foreach (var compilation in new[] { false, true })
        {
            var album = Album(artist: longText, album: longText, compilation: compilation, discNumber: 2, discCount: 2);
            var path = RipNaming.TrackPath(@"D:\M", album, new RipTrackName(3, longText, longText), "flac", D);
            path.Length.Should().BeLessThanOrEqualTo(RipNaming.MaxPath);
            path.Should().EndWith(".flac");
            path.Should().StartWith(RipNaming.AlbumFolder(@"D:\M", album, D) + S);
            Path.GetFileName(path).Should().StartWith("03 - a");
        }
    }

    [Fact]
    public void Truncation_does_not_leave_trailing_dot_or_space()
    {
        var text = new string('a', 150) + ". . . . " + new string('b', 150);
        var path = RipNaming.TrackPath(@"D:\M", Album(artist: text, album: text), new RipTrackName(1, text, "x"), "flac", D);
        path.Length.Should().BeLessThanOrEqualTo(RipNaming.MaxPath);
        foreach (var part in path.Split(S))
        {
            part.Should().NotEndWith(".").And.NotEndWith(" ");
        }
    }

    [Fact]
    public void Truncation_does_not_split_surrogate_pairs()
    {
        var text = string.Concat(Enumerable.Repeat("\U0001F3B5", 200));
        var path = RipNaming.TrackPath(@"D:\M", Album(artist: text, album: text), new RipTrackName(1, text, "x"), "flac", D);
        path.Length.Should().BeLessThanOrEqualTo(RipNaming.MaxPath);
        foreach (var c in path.ToCharArray().Select((ch, i) => (ch, i)))
        {
            if (char.IsHighSurrogate(c.ch))
            {
                char.IsLowSurrogate(path[c.i + 1]).Should().BeTrue();
            }
        }
    }

    [Fact]
    public void Track_folder_is_stable_across_tracks()
    {
        var album = Album(artist: new string('a', 300), album: new string('b', 300));
        var folder = RipNaming.AlbumFolder(@"D:\M", album, D);
        RipNaming.TrackPath(@"D:\M", album, new RipTrackName(1, "x", ""), "flac", D).Should().StartWith(folder + S);
        RipNaming.TrackPath(@"D:\M", album, new RipTrackName(2, new string('c', 300), ""), "flac", D).Should().StartWith(folder + S);
    }

    [Fact]
    public void Base_too_long_throws()
    {
        var act = () => RipNaming.TrackPath(@"D:\" + new string('m', 230), Album(), Song, "flac", D);
        act.Should().Throw<PathTooLongException>();
    }

    [Fact]
    public void LogPath_fits_max_path()
    {
        var logDir = @"D:\" + string.Join(S, Enumerable.Repeat(new string('d', 30), 5)) + S + "Rip logs";
        var longText = new string('a', 300);
        var path = RipNaming.LogPath(logDir, new DateTime(2026, 12, 7, 14, 3, 9),
            Album(artist: longText, album: longText, discNumber: 2, discCount: 3), D);
        path.Length.Should().BeLessThanOrEqualTo(RipNaming.MaxPath);
        path.Should().EndWith(" (Disc 2).log");
        path.Should().StartWith(logDir + S + "2026-12-07 140309 a");

        RipNaming.LogPath(@"D:\L", new DateTime(2026, 12, 7, 14, 3, 9), Album(), D)
            .Should().Be($@"D:\L{S}2026-12-07 140309 Artist - Album.log");
    }

    [Fact]
    public void LogPath_dir_too_long_throws()
    {
        var act = () => RipNaming.LogPath(@"D:\" + new string('m', 225), new DateTime(2026, 12, 7), Album(), D);
        act.Should().Throw<PathTooLongException>();
    }

    [Fact]
    public void LogFileName_format()
    {
        RipNaming.LogFileName(new DateTime(2026, 12, 7, 14, 3, 9), Album(discNumber: 2, discCount: 3), D)
            .Should().Be("2026-12-07 140309 Artist - Album (Disc 2).log");
        RipNaming.LogFileName(new DateTime(2026, 12, 7, 14, 3, 9), Album(artist: "A/B", album: ""), D)
            .Should().Be("2026-12-07 140309 A_B - Unknown Album.log");
        RipNaming.LogFileName(new DateTime(2026, 12, 7, 14, 3, 9), Album(compilation: true), D)
            .Should().Be("2026-12-07 140309 Various Artists - Album.log");
    }
}
