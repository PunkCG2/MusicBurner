namespace MusicBurner.Core.Model;

/// <summary>Inheritance rules between disc-level and track-level metadata (spec §6.3).</summary>
public static class InheritableValue
{
    /// <summary>True if the field exists only at track level (never inherited from the disc).</summary>
    public static bool IsTrackOnly(CdTextField field) => field == CdTextField.Isrc;

    /// <summary>True if the field exists only at disc level (track value is always the disc value).</summary>
    public static bool IsDiscOnly(CdTextField field) =>
        field is CdTextField.UpcEan or CdTextField.Message or CdTextField.Genre;

    /// <summary>Resolves the effective value: own value if present and non-null, else the disc value, else null.</summary>
    public static string? Resolve(IDictionary<CdTextField, string?> own, IDictionary<CdTextField, string?> disc, CdTextField field)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(disc);

        if (IsDiscOnly(field))
        {
            return disc.TryGetValue(field, out var d) ? d : null;
        }

        if (own.TryGetValue(field, out var o) && o is not null)
        {
            return o;
        }

        if (IsTrackOnly(field))
        {
            return null;
        }

        return disc.TryGetValue(field, out var v) ? v : null;
    }
}
