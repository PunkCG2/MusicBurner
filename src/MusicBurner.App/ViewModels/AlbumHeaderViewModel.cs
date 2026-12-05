using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;

namespace MusicBurner.App.ViewModels;

/// <summary>One album header field (a disc value the tracks inherit, spec §6.1 point 2).</summary>
public sealed class HeaderField(AlbumHeaderViewModel owner, CdTextField field) : ObservableObject
{
    /// <summary>The field.</summary>
    public CdTextField Field { get; } = field;

    /// <summary>Disc value ("" when empty). Setting "" clears it.</summary>
    public string Value
    {
        get => owner.Get(Field) ?? "";
        set => owner.Set(Field, value);
    }

    /// <summary>Warning text (charset, UPC/EAN format), or null.</summary>
    public string? Tip => owner.WarningFor(Field);

    /// <summary>The value needs attention.</summary>
    public bool HasWarning => Tip is not null;

    /// <summary>Re-reads the model.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(HasWarning));
    }
}

/// <summary>
/// Album header (spec §6.1 point 2): album title, performer, composer, songwriter, arranger, message, genre
/// and UPC/EAN. Its values are the defaults the tracks inherit (§6.3).
/// </summary>
public sealed class AlbumHeaderViewModel : ObservableObject
{
    /// <summary>Fields shown in the header, in display order.</summary>
    public static readonly IReadOnlyList<CdTextField> Fields =
    [
        CdTextField.Title, CdTextField.Performer, CdTextField.Composer, CdTextField.Songwriter,
        CdTextField.Arranger, CdTextField.Genre, CdTextField.Message, CdTextField.UpcEan,
    ];

    private readonly DiscMetadata _disc;
    private readonly Func<bool> _asciiOnly;
    private readonly Dictionary<CdTextField, HeaderField> _fields = [];
    private readonly Func<string?> _firstTrackPath;
    private readonly Func<string, byte[]?> _readEmbedded;
    private (string? Cover, string? Track)? _previewKey;
    private byte[]? _preview;
    private bool _previewEmbedded;

    /// <summary>Creates the header over <paramref name="disc"/>.</summary>
    /// <param name="disc">Disc values (edited in place).</param>
    /// <param name="asciiOnly">Current CD-Text charset choice.</param>
    /// <param name="firstTrackPath">Source file of the first present track (its embedded cover is shown when no album
    /// cover is set); null: none.</param>
    /// <param name="readEmbedded">Reads a file's embedded front cover; defaults to <see cref="CoverImage.ReadEmbedded"/>.</param>
    public AlbumHeaderViewModel(DiscMetadata disc, Func<bool> asciiOnly, Func<string?>? firstTrackPath = null,
                                Func<string, byte[]?>? readEmbedded = null)
    {
        _disc = disc;
        _asciiOnly = asciiOnly;
        _firstTrackPath = firstTrackPath ?? (() => null);
        _readEmbedded = readEmbedded ?? CoverImage.ReadEmbedded;
        foreach (var f in Fields) _fields[f] = new HeaderField(this, f);
    }

    /// <summary>Raised after a disc value changed.</summary>
    public event EventHandler<CdTextField>? FieldChanged;

    /// <summary>Raised after the album cover changed.</summary>
    public event EventHandler? CoverChanged;

    /// <summary>
    /// Album cover (<see cref="DiscMetadata.Cover"/>): an image path the tracks inherit as front cover, "" to remove
    /// the front cover from the files, null when not set (the files keep their pictures).
    /// </summary>
    public string? Cover => _disc.Cover;

    /// <summary>Sets the album cover (see <see cref="Cover"/>).</summary>
    public void SetCover(string? value)
    {
        if (_disc.Cover == value) return;
        _disc.Cover = value;
        RefreshCover();
        CoverChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// "Remove": the album cover becomes "" (the front cover is removed from the files when tags are saved), or null
    /// when only a chosen image was shown (the files have no cover of their own to remove).
    /// </summary>
    public void RemoveCover()
    {
        if (Cover is { Length: > 0 } && EmbeddedCover() is null) SetCover(null);
        else SetCover("");
    }

    /// <summary>Undoes "Remove": no album cover set, the files keep their pictures.</summary>
    public void RestoreCover() => SetCover(null);

    /// <summary>
    /// Image bytes shown in the header thumbnail: the album cover file, else (none set) the first track's embedded
    /// cover; null when there is none or the cover is removed.
    /// </summary>
    public byte[]? CoverPreview
    {
        get
        {
            var key = (Cover, Cover is null ? _firstTrackPath() : null);
            if (_previewKey != key)
            {
                _previewKey = key;
                _previewEmbedded = Cover is null;
                _preview = Cover switch
                {
                    null => key.Item2 is { } track ? _readEmbedded(track) : null,
                    "" => null,
                    var path => CoverImage.ReadFile(path),
                };
            }

            return _preview;
        }
    }

    /// <summary>The thumbnail shows an image.</summary>
    public bool HasCoverPreview => CoverPreview is not null;

    /// <summary>"Remove" applies (something is shown or set, and not already removed).</summary>
    public bool CanRemoveCover => Cover is { Length: > 0 } || (Cover is null && HasCoverPreview);

    /// <summary>The cover was removed ("Restore" applies).</summary>
    public bool IsCoverRemoved => Cover is "";

    /// <summary>Thumbnail tooltip: the chosen file, the embedded cover of the first track, removed, or none.</summary>
    public string CoverTip
    {
        get
        {
            var loc = Localizer.Instance;
            return Cover switch
            {
                "" => loc["CoverRemovedTip"],
                { } path => HasCoverPreview ? path : loc.Format("CoverUnreadable", Path.GetFileName(path), loc["ImportFileNotFound"]),
                null when HasCoverPreview && _previewEmbedded => loc["CoverEmbeddedTip"],
                _ => loc["CoverNoneTip"],
            };
        }
    }

    /// <summary>Re-reads the cover thumbnail (album cover or first track changed).</summary>
    public void RefreshCover()
    {
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(CoverPreview));
        OnPropertyChanged(nameof(HasCoverPreview));
        OnPropertyChanged(nameof(CanRemoveCover));
        OnPropertyChanged(nameof(IsCoverRemoved));
        OnPropertyChanged(nameof(CoverTip));
    }

    private byte[]? EmbeddedCover() => _firstTrackPath() is { } track ? _readEmbedded(track) : null;

    /// <summary>Album title.</summary>
    public HeaderField Title => _fields[CdTextField.Title];

    /// <summary>Album performer.</summary>
    public HeaderField Performer => _fields[CdTextField.Performer];

    /// <summary>Composer.</summary>
    public HeaderField Composer => _fields[CdTextField.Composer];

    /// <summary>Songwriter (lyricist).</summary>
    public HeaderField Songwriter => _fields[CdTextField.Songwriter];

    /// <summary>Arranger.</summary>
    public HeaderField Arranger => _fields[CdTextField.Arranger];

    /// <summary>Genre.</summary>
    public HeaderField Genre => _fields[CdTextField.Genre];

    /// <summary>Disc message.</summary>
    public HeaderField Message => _fields[CdTextField.Message];

    /// <summary>UPC/EAN (MCN).</summary>
    public HeaderField UpcEan => _fields[CdTextField.UpcEan];

    /// <summary>Disc value, or null.</summary>
    public string? Get(CdTextField f) => _disc.Values.TryGetValue(f, out var v) ? v : null;

    /// <summary>Sets a disc value; null or "" clears it. A valid UPC/EAN is stored as digits only.</summary>
    public void Set(CdTextField f, string? value)
    {
        value = string.IsNullOrEmpty(value) ? null : value;
        if (f == CdTextField.UpcEan && CodeValidation.TryNormalizeUpc(value, out var upc)) value = upc;
        if (Get(f) == value) return;
        _disc.Values[f] = value;
        _fields[f].Refresh();
        FieldChanged?.Invoke(this, f);
    }

    /// <summary>Warning text for <paramref name="f"/>, or null.</summary>
    public string? WarningFor(CdTextField f)
    {
        var v = Get(f);
        if (string.IsNullOrEmpty(v)) return null;
        if (f == CdTextField.UpcEan) return CodeValidation.TryNormalizeUpc(v, out _) ? null : Localizer.Instance["CellUpcInvalid"];
        var (text, changed) = Transliterator.ToCharset(v, _asciiOnly());
        return changed ? Localizer.Instance.Format("CellCharsetWarning", text) : null;
    }

    /// <summary>Re-reads every field.</summary>
    public void Refresh()
    {
        foreach (var f in _fields.Values) f.Refresh();
        RefreshCover();
    }
}
