namespace MusicBurner.App.ViewModels;

/// <summary>
/// Project figures the LCD needs. Until the track table (Task 15) owns the project, the composition
/// root supplies them (demo values with <c>--demo</c>, <see cref="Empty"/> otherwise).
/// </summary>
public sealed record ProjectSummary(string? Album, string? Artist, long UsedSectors, int Tracks, double CdTextPercent)
{
    /// <summary>No tracks.</summary>
    public static ProjectSummary Empty { get; } = new(null, null, 0, 0, 0);
}
