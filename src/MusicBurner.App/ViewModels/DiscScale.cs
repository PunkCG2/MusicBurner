namespace MusicBurner.App.ViewModels;

/// <summary>Disc-size rules shared by the LCD model and the minute ruler (no UI dependencies).</summary>
public static class DiscScale
{
    /// <summary>Capacities up to this many minutes are Mini CDs (8 cm, 21–24 min).</summary>
    public const double MiniCdMaxMinutes = 30;

    /// <summary>A regular ruler label closer than this fraction of the capacity to the final mark is hidden.</summary>
    public const double FinalLabelClearanceFraction = 0.05;

    /// <summary>True for Mini CD capacities.</summary>
    public static bool IsMiniCd(double capacityMinutes) => capacityMinutes <= MiniCdMaxMinutes;
}
