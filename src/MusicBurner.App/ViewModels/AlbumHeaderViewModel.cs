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
public sealed class AlbumHeaderViewModel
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

    /// <summary>Creates the header over <paramref name="disc"/>.</summary>
    public AlbumHeaderViewModel(DiscMetadata disc, Func<bool> asciiOnly)
    {
        _disc = disc;
        _asciiOnly = asciiOnly;
        foreach (var f in Fields) _fields[f] = new HeaderField(this, f);
    }

    /// <summary>Raised after a disc value changed.</summary>
    public event EventHandler<CdTextField>? FieldChanged;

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
    }
}
