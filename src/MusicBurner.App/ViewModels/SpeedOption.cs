namespace MusicBurner.App.ViewModels;

/// <summary>
/// One entry of the speed dropdown (spec §6.4). <paramref name="LabelKey"/> is a resource key
/// (<see cref="SafestKey"/>, <see cref="RecommendedKey"/>, <see cref="MaxKey"/>) or empty for unlabeled speeds.
/// </summary>
public sealed record SpeedOption(int X, string LabelKey)
{
    /// <summary>Label of the lowest speed.</summary>
    public const string SafestKey = "SpeedSafest";

    /// <summary>Label of the default speed.</summary>
    public const string RecommendedKey = "SpeedRecommended";

    /// <summary>Label of the highest speed.</summary>
    public const string MaxKey = "SpeedMax";

    /// <summary>Compact text shown on the closed dropdown, e.g. <c>16x</c>.</summary>
    public string Short => $"{X}x";

    /// <summary>
    /// Builds the dropdown from the speeds the drive reports for the loaded disc (ascending, de-duplicated).
    /// The default is <paramref name="preferred"/> if present, else the nearest lower speed, else the lowest.
    /// "Recommended" wins over "safest"/"max" when the default is also the lowest or highest speed.
    /// Without reported speeds the list holds only <paramref name="preferred"/>.
    /// </summary>
    public static (IReadOnlyList<SpeedOption> Items, SpeedOption Default) FromDrive(IReadOnlyList<int> speedsX,
                                                                                  int preferred = 16)
    {
        var speeds = speedsX.Where(s => s > 0).Distinct().Order().ToList();
        if (speeds.Count == 0) speeds.Add(preferred);

        var below = speeds.Where(s => s <= preferred).ToList();
        var chosen = below.Count > 0 ? below[^1] : speeds[0];

        var items = speeds.Select(s => new SpeedOption(s,
            s == chosen ? RecommendedKey
            : s == speeds[0] ? SafestKey
            : s == speeds[^1] ? MaxKey
            : string.Empty)).ToList();
        return (items, items.Single(i => i.X == chosen));
    }
}
