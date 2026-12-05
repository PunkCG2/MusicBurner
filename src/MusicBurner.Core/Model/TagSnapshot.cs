namespace MusicBurner.Core.Model;

/// <summary>
/// Tag values of a track as they were when it entered the project (import, or opening a project saved without a
/// snapshot). "Save tags to files" writes only what differs from it. Empty values are stored as null.
/// </summary>
/// <param name="CdText">Effective CD-Text values of the track (own or inherited).</param>
/// <param name="Extra">Extra values (year, comment, label, track/disc number, ...).</param>
/// <param name="Disc">Album header values (title, performer, genre, UPC/EAN) at that time.</param>
public sealed record TagSnapshot(
    IReadOnlyDictionary<CdTextField, string?> CdText,
    IReadOnlyDictionary<string, string?> Extra,
    IReadOnlyDictionary<CdTextField, string?> Disc)
{
    /// <summary>Value of <paramref name="f"/> in <see cref="CdText"/>, or null.</summary>
    public string? TrackValue(CdTextField f) => CdText.TryGetValue(f, out var v) ? v : null;

    /// <summary>Value of <paramref name="key"/> in <see cref="Extra"/>, or null.</summary>
    public string? ExtraValue(string key) => Extra.TryGetValue(key, out var v) ? v : null;

    /// <summary>Value of <paramref name="f"/> in <see cref="Disc"/>, or null.</summary>
    public string? DiscValue(CdTextField f) => Disc.TryGetValue(f, out var v) ? v : null;
}
