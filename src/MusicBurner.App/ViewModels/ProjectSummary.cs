namespace MusicBurner.App.ViewModels;

/// <summary>
/// Project figures the LCD needs, computed by the track table (<see cref="TrackListViewModel.Summary"/>).
/// <paramref name="MissingTracks"/> counts tracks whose source file is missing: REC stays blocked while any is.
/// </summary>
public sealed record ProjectSummary(string? Album, string? Artist, long UsedSectors, int Tracks, double CdTextPercent,
                                    int MissingTracks = 0)
{
    /// <summary>No tracks.</summary>
    public static ProjectSummary Empty { get; } = new(null, null, 0, 0, 0);
}
