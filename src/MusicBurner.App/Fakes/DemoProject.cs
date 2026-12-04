using MusicBurner.Core.Model;

namespace MusicBurner.App.Fakes;

/// <summary>
/// The <c>--demo</c> project: the album from the hifi-v3 mockup ("Noches de ruta" by Los Faros) with six
/// tracks. The constants are reference LCD figures used by tests (57:10 of audio in 12 tracks, CD-Text 41 %).
/// </summary>
public static class DemoProject
{
    /// <summary>Album title.</summary>
    public const string Album = "Noches de ruta";

    /// <summary>Album artist.</summary>
    public const string Artist = "Los Faros";

    /// <summary>Program sectors used (57:10).</summary>
    public const long UsedSectors = ((57 * 60) + 10) * 75;

    /// <summary>Track count.</summary>
    public const int Tracks = 12;

    /// <summary>CD-Text block usage, percent.</summary>
    public const double CdTextPercent = 41;

    /// <summary>Builds the demo project (source files are fictitious and not checked).</summary>
    public static BurnProject Create()
    {
        var p = new BurnProject();
        p.Disc.Values[CdTextField.Title] = Album;
        p.Disc.Values[CdTextField.Performer] = Artist;
        p.Disc.Values[CdTextField.Composer] = "M. Ríos";
        p.Disc.Values[CdTextField.Genre] = "Rock";

        (string Title, int Seconds, string? Performer, string? Composer)[] tracks =
        [
            ("Luz de neón", 252, null, null),
            ("Carretera vacía", 228, "Los Faros ft. Ana Vela", null),
            ("Marea alta", 301, null, "J. Paz"),
            ("Polvo y cobre", 213, null, null),
            ("Kilómetro cero", 280, null, null),
            ("Ventanilla", 237, null, null),
        ];

        for (var i = 0; i < tracks.Length; i++)
        {
            var (title, seconds, performer, composer) = tracks[i];
            var t = new TrackItem
            {
                SourcePath = Path.Combine(Path.GetTempPath(), "Los Faros - Noches de ruta", $"{i + 1:00} {title}.flac"),
                SourceFrames = seconds * 44100L,
            };
            t.Own[CdTextField.Title] = title;
            if (performer is not null) t.Own[CdTextField.Performer] = performer;
            if (composer is not null) t.Own[CdTextField.Composer] = composer;
            t.Extra["Year"] = "2024";
            p.Tracks.Add(t);
        }

        return p;
    }
}
