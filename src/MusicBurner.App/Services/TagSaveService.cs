using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.Services;

/// <summary>Result of <see cref="TagSaveService.SaveAll"/>.</summary>
/// <param name="Saved">Files written.</param>
/// <param name="Failed">Files that could not be written, with the reason.</param>
public sealed record TagSaveResult(int Saved, IReadOnlyList<(string Path, string Error)> Failed);

/// <summary>
/// "Save tags to files" (spec §11.2): writes the CD-Text values and the Extra fields of every track back into its
/// source file in the native tag format, with the album values (title, album artist, genre, UPC/EAN) as disc tags.
/// The UI asks for confirmation first; this never runs on its own.
/// </summary>
public sealed class TagSaveService
{
    /// <summary>Track CD-Text fields written to the files.</summary>
    public static readonly IReadOnlyList<CdTextField> TrackFields =
        [CdTextField.Title, CdTextField.Performer, CdTextField.Songwriter, CdTextField.Composer, CdTextField.Arranger, CdTextField.Isrc];

    /// <summary>Extra keys edited in the table: written with their value, or removed when empty.</summary>
    public static readonly IReadOnlyList<string> EditableExtra = [ExtraKeys.Year, ExtraKeys.Comment, ExtraKeys.Label];

    private readonly Action<string, IReadOnlyDictionary<CdTextField, string?>, IReadOnlyDictionary<string, string?>,
        IReadOnlyDictionary<DiscTagField, string?>?> _write;

    /// <summary>Creates the service; <paramref name="write"/> defaults to <see cref="TagWriter.Write"/>.</summary>
    public TagSaveService(Action<string, IReadOnlyDictionary<CdTextField, string?>, IReadOnlyDictionary<string, string?>,
        IReadOnlyDictionary<DiscTagField, string?>?>? write = null) => _write = write ?? TagWriter.Write;

    /// <summary>Writes every present track of <paramref name="p"/>; missing files and write errors are reported, not thrown.</summary>
    public TagSaveResult SaveAll(BurnProject p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var disc = new Dictionary<DiscTagField, string?>
        {
            [DiscTagField.AlbumTitle] = DiscValue(p, CdTextField.Title),
            [DiscTagField.AlbumArtist] = DiscValue(p, CdTextField.Performer),
            [DiscTagField.Genre] = DiscValue(p, CdTextField.Genre),
            [DiscTagField.Upc] = DiscValue(p, CdTextField.UpcEan),
        };

        var saved = 0;
        var failed = new List<(string, string)>();
        foreach (var t in p.Tracks)
        {
            if (t.IsMissing || !File.Exists(t.SourcePath))
            {
                failed.Add((t.SourcePath, Localization.Localizer.Instance["ImportFileNotFound"]));
                continue;
            }

            // Each track gets its effective value: an inherited value is written explicitly, like on the disc.
            var cdText = TrackFields.ToDictionary(f => f, f => Empty(p.Effective(t, f)));
            var extra = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var k in EditableExtra) extra[k] = t.Extra.TryGetValue(k, out var v) ? Empty(v) : null;

            // Other Extra keys (cover path, ...) only when set: an absent cover must not remove the embedded one.
            foreach (var (k, v) in t.Extra)
            {
                if (!extra.ContainsKey(k) && !string.IsNullOrEmpty(v)) extra[k] = v;
            }

            try
            {
                _write(t.SourcePath, cdText, extra, disc);
                saved++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed.Add((t.SourcePath, ex.Message));
            }
        }

        return new TagSaveResult(saved, failed);
    }

    private static string? DiscValue(BurnProject p, CdTextField f) =>
        p.Disc.Values.TryGetValue(f, out var v) ? Empty(v) : null;

    private static string? Empty(string? v) => string.IsNullOrEmpty(v) ? null : v;
}
