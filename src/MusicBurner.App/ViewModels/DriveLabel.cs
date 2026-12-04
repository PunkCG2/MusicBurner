using System.Text.RegularExpressions;

namespace MusicBurner.App.ViewModels;

/// <summary>
/// Short recorder label for the LCD and the status bar, as in the spec mockup: drive letter plus model, e.g.
/// <c>F: GU90N</c> for IMAPI2's "HL-DT-ST DVD+-RW GU90N (F:\)". Names without a "(X:\)" suffix are kept as they are.
/// </summary>
public static partial class DriveLabel
{
    /// <summary>Short label of <paramref name="displayName"/>.</summary>
    public static string Short(string displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        var m = Suffix().Match(displayName);
        if (!m.Success) return displayName;
        var product = displayName[..m.Index].Trim();
        var model = product.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return model is null ? $"{m.Groups[1].Value}:" : $"{m.Groups[1].Value}: {model}";
    }

    [GeneratedRegex(@"\s*\(([A-Za-z]):\\?\)\s*$")]
    private static partial Regex Suffix();
}
