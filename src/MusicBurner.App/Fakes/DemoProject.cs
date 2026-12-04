namespace MusicBurner.App.Fakes;

/// <summary>
/// Figures the <c>--demo</c> run shows until the track table (Task 15) supplies a real project:
/// the album from the hifi-v3 mockup, 57:10 of audio in 12 tracks with CD-Text at 41 %.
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
}
