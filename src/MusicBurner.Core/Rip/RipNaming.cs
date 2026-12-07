using System.Globalization;
using System.Text;

namespace MusicBurner.Core.Rip;

/// <summary>
/// Folder and file names of a rip (rip design §5.3):
/// <c>Base\&lt;Album artist&gt;\&lt;Album&gt;\[Disc &lt;N&gt;\]&lt;NN&gt; - &lt;Title&gt;.&lt;ext&gt;</c>, or for a compilation
/// <c>Base\Various Artists\&lt;Album&gt;\[Disc &lt;N&gt;\]&lt;NN&gt; - &lt;Artist&gt; - &lt;Title&gt;.&lt;ext&gt;</c>.
/// </summary>
/// <remarks>
/// Pure string code, the same on every OS: Windows file-name rules apply on Linux too, so a collection
/// stays portable. Components are joined with <see cref="Path.DirectorySeparatorChar"/> (no
/// <see cref="Path.Combine(string, string)"/>, which would let a rooted component replace the base);
/// every component is sanitized, so none can contain a separator or be "." / "..", and the result
/// never leaves the base folder. The album folder is capped so that it is the same for every track
/// and leaves at least <see cref="FileNameReserve"/> characters for the file name.
/// </remarks>
public static class RipNaming
{
    /// <summary>Maximum length of a whole track path.</summary>
    public const int MaxPath = 240;

    /// <summary>Artist folder of a compilation.</summary>
    public const string VariousArtists = "Various Artists";

    /// <summary>Characters always left for the file name (separator excluded) when capping the album folder.</summary>
    public const int FileNameReserve = 64;

    /// <summary>Maximum length of a log file name.</summary>
    public const int MaxLogFileName = 180;

    private const string Separator = " - ";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// Makes one path component valid on Windows (and so on Linux): <c>\ / : * ? " &lt; &gt; |</c> and control
    /// characters become '_', trailing spaces and dots are removed, a reserved device name (CON, NUL, COM1…,
    /// also before an extension) gets '_' appended, and an empty result becomes "_".
    /// </summary>
    public static string Sanitize(string component)
    {
        ArgumentNullException.ThrowIfNull(component);
        var sb = new StringBuilder(component.Length);
        foreach (var c in component)
        {
            sb.Append(IsInvalid(c) ? '_' : c);
        }
        return Finish(sb.ToString());
    }

    /// <summary>The album folder: base, artist (or <see cref="VariousArtists"/>), album, and "Disc N" when DiscCount &gt; 1.</summary>
    /// <exception cref="PathTooLongException">The base folder leaves no room for the names.</exception>
    public static string AlbumFolder(string baseDir, RipAlbum album, RipNamingDefaults d)
    {
        ArgumentNullException.ThrowIfNull(album);
        ArgumentNullException.ThrowIfNull(d);
        var root = TrimBase(baseDir);
        var artist = album.IsCompilation ? VariousArtists : OrDefault(album.AlbumArtist, d.UnknownArtist);
        var albumName = OrDefault(album.Album, d.UnknownAlbum);
        var disc = DiscFolder(album);

        var fixedLength = root.Length + 2 + (disc is null ? 0 : 1 + disc.Length);
        var budget = MaxPath - FileNameReserve - 1 - fixedLength;
        var parts = Fit([Sanitize(artist), Sanitize(albumName)], budget);

        var sep = Path.DirectorySeparatorChar;
        var folder = $"{root}{sep}{parts[0]}{sep}{parts[1]}";
        return disc is null ? folder : $"{folder}{sep}{disc}";
    }

    /// <summary>Full path of a track file, at most <see cref="MaxPath"/> characters, extension kept.</summary>
    /// <param name="extension">"flac", "mp3"…, with or without the leading dot.</param>
    /// <exception cref="PathTooLongException">The base folder leaves no room for the names.</exception>
    public static string TrackPath(string baseDir, RipAlbum album, RipTrackName track, string extension, RipNamingDefaults d)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(extension);
        var ext = extension.TrimStart('.');
        if (ext.Length == 0)
        {
            throw new ArgumentException("Extension is empty.", nameof(extension));
        }

        var folder = AlbumFolder(baseDir, album, d);
        var prefix = track.Number.ToString("D2", CultureInfo.InvariantCulture) + Separator;
        var suffix = "." + ext;
        var title = Sanitize(TitleOrDefault(track, d));
        var budget = MaxPath - folder.Length - 1 - prefix.Length - suffix.Length;

        string name;
        if (album.IsCompilation)
        {
            var parts = Fit([Sanitize(OrDefault(track.Artist, d.UnknownArtist)), title], budget - Separator.Length);
            name = parts[0] + Separator + parts[1];
        }
        else
        {
            name = Fit([title], budget)[0];
        }
        return $"{folder}{Path.DirectorySeparatorChar}{prefix}{name}{suffix}";
    }

    /// <summary>
    /// Log file name: "yyyy-MM-dd HHmmss &lt;Artist&gt; - &lt;Album&gt;[ (Disc N)].log" (rip design §6.6), sanitized,
    /// at most <see cref="MaxLogFileName"/> characters.
    /// </summary>
    public static string LogFileName(DateTime localTime, RipAlbum album, RipNamingDefaults d)
        => BuildLogFileName(localTime, album, d, MaxLogFileName);

    /// <summary>
    /// Full log path: <paramref name="logDir"/> joined (same rule as <see cref="TrackPath"/>) with the
    /// <see cref="LogFileName"/>, its artist/album trimmed so the whole path is at most <see cref="MaxPath"/>.
    /// </summary>
    /// <exception cref="PathTooLongException">The log folder leaves no room for the name.</exception>
    public static string LogPath(string logDir, DateTime localTime, RipAlbum album, RipNamingDefaults d)
    {
        var root = TrimBase(logDir);
        var name = BuildLogFileName(localTime, album, d, Math.Min(MaxLogFileName, MaxPath - root.Length - 1));
        return $"{root}{Path.DirectorySeparatorChar}{name}";
    }

    private static string BuildLogFileName(DateTime localTime, RipAlbum album, RipNamingDefaults d, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(album);
        ArgumentNullException.ThrowIfNull(d);
        var artist = album.IsCompilation ? VariousArtists : OrDefault(album.AlbumArtist, d.UnknownArtist);
        var albumName = OrDefault(album.Album, d.UnknownAlbum);
        var disc = DiscFolder(album);

        var prefix = localTime.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture) + " ";
        var suffix = (disc is null ? "" : $" ({disc})") + ".log";
        var parts = Fit([Sanitize(artist), Sanitize(albumName)], maxLength - prefix.Length - Separator.Length - suffix.Length);
        return prefix + parts[0] + Separator + parts[1] + suffix;
    }

    private static string? DiscFolder(RipAlbum album)
        => album.DiscCount > 1 && album.DiscNumber >= 1
            ? "Disc " + album.DiscNumber.Value.ToString(CultureInfo.InvariantCulture)
            : null;

    private static string TitleOrDefault(RipTrackName track, RipNamingDefaults d)
        => string.IsNullOrWhiteSpace(track.Title)
            ? string.Format(CultureInfo.InvariantCulture, d.TrackFormat, track.Number.ToString("D2", CultureInfo.InvariantCulture))
            : track.Title;

    private static string OrDefault(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string TrimBase(string baseDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDir);
        return baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsInvalid(char c)
        => char.IsControl(c) || c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|';

    /// <summary>Trailing spaces/dots removed, empty to "_", reserved device names get "_" after the stem.</summary>
    private static string Finish(string s)
    {
        s = s.TrimEnd(' ', '.');
        if (s.Length == 0)
        {
            return "_";
        }
        var dot = s.IndexOf('.', StringComparison.Ordinal);
        var stem = dot < 0 ? s : s[..dot];
        return ReservedNames.Contains(stem) ? stem + "_" + s[stem.Length..] : s;
    }

    /// <summary>Shortens the longest part, one character at a time, until all parts together fit in <paramref name="budget"/>.</summary>
    private static string[] Fit(string[] parts, int budget)
    {
        if (budget < parts.Length)
        {
            throw new PathTooLongException($"The base folder is too long: the rip path would exceed {MaxPath} characters.");
        }
        while (parts.Sum(p => p.Length) > budget)
        {
            var longest = 0;
            for (var i = 1; i < parts.Length; i++)
            {
                if (parts[i].Length > parts[longest].Length)
                {
                    longest = i;
                }
            }
            parts[longest] = Truncate(parts[longest], parts[longest].Length - 1);
        }
        return parts;
    }

    /// <summary>A sanitized component of at most <paramref name="max"/> (≥ 1) characters, never splitting a surrogate pair.</summary>
    private static string Truncate(string s, int max)
    {
        for (var n = max; n >= 1; n--)
        {
            var cut = n;
            if (char.IsHighSurrogate(s[cut - 1]))
            {
                cut--;
            }
            var candidate = Finish(s[..cut]);
            if (candidate.Length <= max)
            {
                return candidate;
            }
        }
        return "_";
    }
}
