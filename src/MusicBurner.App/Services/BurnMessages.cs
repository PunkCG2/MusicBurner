using MusicBurner.App.Localization;
using MusicBurner.Audio;

namespace MusicBurner.App.Services;

/// <summary>
/// Localized texts for <see cref="BurnOutcome"/> codes: blocking checks, <c>BurnException</c> codes of the optical
/// engine (NoAtip, OverCapacity, TestWriteNotHonored, ExclusiveAccessDenied, TransportError, DriveError, NoDisc, ...)
/// and <see cref="UnsupportedAudioReason"/>s. Resource keys are <c>Burn_&lt;Code&gt;</c>; unknown codes fall back to a
/// generic text with the code.
/// </summary>
public static class BurnMessages
{
    /// <summary>Main message of <paramref name="o"/> (null for a plain success or a user cancel without code).</summary>
    public static string? Describe(BurnOutcome o, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        loc ??= Localizer.Instance;
        if (o.Result == BurnResult.Success) return null;
        if (o.Code is null) return o.Result == BurnResult.Cancelled ? loc["Burn_Cancelled"] : null;
        return ForCode(o.Code, o.Detail, loc);
    }

    /// <summary>Text of one code; <paramref name="detail"/> fills <c>{0}</c> (track, file name, sizes or drive message).</summary>
    public static string ForCode(string code, string? detail = null, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        loc ??= Localizer.Instance;
        var key = "Burn_" + code;
        var text = loc[key];
        if (text == key) return loc.Format("Burn_Unknown", code, detail ?? "");
        return text.Contains("{0}", StringComparison.Ordinal) ? loc.Format(key, detail ?? "") : text;
    }

    /// <summary>
    /// Text of the REC result dialog. A burn whose verification found errors leads with that failure
    /// (<c>Verification failed: 2 tracks with errors</c>) before the burn summary; then warnings and the advice.
    /// </summary>
    public static string OutcomeText(BurnOutcome o, int copiesRequested, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        loc ??= Localizer.Instance;
        var nl = Environment.NewLine;
        string text;
        if (o.Result == BurnResult.Success)
        {
            text = o.Simulated ? loc["BurnDoneSimulated"] : loc.Format("BurnDone", o.CopiesDone, Math.Max(1, copiesRequested));
            if (!o.VerifyOk)
            {
                var tracks = o.Reports.Sum(r => r.Tracks.Count(t => !t.Ok));
                var lead = tracks switch
                {
                    0 => loc["VerifyFailedLeadOther"],
                    1 => loc["VerifyFailedLeadOne"],
                    _ => loc.Format("VerifyFailedLead", tracks),
                };
                text = lead + nl + nl + text;
            }

            if (QuickCoverageText(o, loc) is { } quick) text += nl + quick;
        }
        else
        {
            text = Describe(o, loc) ?? loc["Burn_Cancelled"];
        }

        var notes = Warnings(o, loc);
        if (notes.Count > 0) text += nl + nl + loc["BurnNotes"] + nl + string.Join(nl, notes);
        if (!o.VerifyOk) text += nl + nl + loc["VerifySuggest"];
        return text;
    }

    /// <summary>
    /// <c>Quick verification: 19 % of the audio checked.</c> when a report of <paramref name="o"/> comes from a quick
    /// (sampling) verification (the lowest coverage of them); null otherwise.
    /// </summary>
    public static string? QuickCoverageText(BurnOutcome o, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        loc ??= Localizer.Instance;
        var sampled = o.Reports.Where(r => r.Sampled).ToList();
        return sampled.Count == 0 ? null : QuickCoverageText(sampled.Min(r => r.Coverage), loc);
    }

    /// <summary><c>Quick verification: n % of the audio checked.</c> (whole percent, at least 1 when anything was checked).</summary>
    public static string QuickCoverageText(double coverage, Localizer? loc = null)
    {
        loc ??= Localizer.Instance;
        var pct = (int)Math.Floor(Math.Clamp(coverage, 0, 1) * 100);
        if (pct == 0 && coverage > 0) pct = 1;
        return loc.Format("VerifyQuickCoverage", pct);
    }

    /// <summary>Texts of the warnings of <paramref name="o"/> (codes may carry a detail after ':').</summary>
    public static IReadOnlyList<string> Warnings(BurnOutcome o, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(o);
        return o.Warnings.Select(w => WarningText(w, loc)).ToList();
    }

    /// <summary>Text of one warning code (it may carry a detail after ':', e.g. <c>VerifyFailed:read error</c>).</summary>
    public static string WarningText(string warning, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(warning);
        var i = warning.IndexOf(':', StringComparison.Ordinal);
        return i < 0 ? ForCode(warning, null, loc) : ForCode(warning[..i], warning[(i + 1)..], loc);
    }

    /// <summary>Localized reason of an audio file that cannot be used (import and burn).</summary>
    public static string ForAudio(UnsupportedAudioException ex, Localizer? loc = null)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ForCode("Audio" + ex.Reason, Path.GetFileName(ex.Path), loc);
    }
}
