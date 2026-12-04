using MusicBurner.Core.Model;

namespace MusicBurner.Core.CdText;

/// <summary>Live CD-Text space usage (spec §7.2): 100 % = 253 text packs (SIZE_INFO packs excluded).</summary>
public static class CdTextUsage
{
    /// <summary>Percentage of the 253-text-pack budget that <paramref name="p"/> needs. Above 100 blocks REC.</summary>
    public static double Percent(BurnProject p, CdTextOptions o)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(o);
        int textPacks = CdTextEncoder.CountTextPacks(p, o);
        return textPacks * 100.0 / CdTextEncoder.MaxTextPacks;
    }
}
