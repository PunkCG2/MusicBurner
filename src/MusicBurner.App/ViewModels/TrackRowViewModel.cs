using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Tags;

namespace MusicBurner.App.ViewModels;

/// <summary>One editable cell of the track table: shown value plus inheritance and warning state.</summary>
public abstract class CellViewModel : ObservableObject
{
    /// <summary>Text shown and edited in the cell ("" when empty).</summary>
    public abstract string Value { get; set; }

    /// <summary>The shown value comes from the album header (drawn grey italic, spec §6.3).</summary>
    public virtual bool IsInherited => false;

    /// <summary>The value needs attention (charset, code format); <see cref="Tip"/> says why.</summary>
    public bool HasWarning => Tip is not null;

    /// <summary>Warning text, or null.</summary>
    public abstract string? Tip { get; }

    /// <summary>Re-reads the model (header edit, settings change, language change).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(IsInherited));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(HasWarning));
    }
}

/// <summary>A CD-Text cell (title, performer, ...). Empty own value inherits from the album header.</summary>
public sealed class FieldCell(TrackRowViewModel row, CdTextField field) : CellViewModel
{
    /// <summary>The field.</summary>
    public CdTextField Field { get; } = field;

    /// <inheritdoc />
    public override string Value
    {
        get => row.Get(Field) ?? "";
        set => row.Set(Field, value);
    }

    /// <inheritdoc />
    public override bool IsInherited => row.IsInherited(Field);

    /// <inheritdoc />
    public override string? Tip => row.WarningFor(Field);
}

/// <summary>
/// An "Extra" cell (year, comment, label, cover path): stored in <see cref="TrackItem.Extra"/>, no inheritance (the
/// cover inherits the album cover through <see cref="TrackRowViewModel.EffectiveCover"/>).
/// </summary>
public sealed class ExtraCell(TrackRowViewModel row, string key) : CellViewModel
{
    /// <summary><see cref="ExtraKeys"/> key.</summary>
    public string Key { get; } = key;

    /// <inheritdoc />
    public override string Value
    {
        get => row.GetExtra(Key) ?? "";
        set => row.SetExtra(Key, value);
    }

    /// <inheritdoc />
    public override string? Tip => null;
}

/// <summary>One row of the track table over a <see cref="TrackItem"/> (spec §6.3).</summary>
public sealed partial class TrackRowViewModel : ObservableObject
{
    /// <summary>CD-Text fields editable per track, in column order.</summary>
    public static readonly IReadOnlyList<CdTextField> Fields =
        [CdTextField.Title, CdTextField.Performer, CdTextField.Composer, CdTextField.Songwriter, CdTextField.Arranger, CdTextField.Isrc];

    /// <summary>Extra keys editable per track, in column order.</summary>
    public static readonly IReadOnlyList<string> ExtraFields = [ExtraKeys.Year, ExtraKeys.Comment, ExtraKeys.Label, ExtraKeys.Cover];

    private readonly DiscMetadata _disc;
    private readonly Func<bool> _asciiOnly;
    private readonly Action<TrackRowViewModel> _changed;
    private readonly Dictionary<CdTextField, FieldCell> _cells = [];
    private readonly Dictionary<string, ExtraCell> _extra = new(StringComparer.Ordinal);

    /// <summary>Creates a row.</summary>
    /// <param name="item">Track model (edited in place).</param>
    /// <param name="disc">Album header values the track inherits.</param>
    /// <param name="asciiOnly">Current CD-Text charset choice.</param>
    /// <param name="changed">Called after any edit of this row.</param>
    public TrackRowViewModel(TrackItem item, DiscMetadata disc, Func<bool> asciiOnly, Action<TrackRowViewModel>? changed = null)
    {
        Item = item;
        _disc = disc;
        _asciiOnly = asciiOnly;
        _changed = changed ?? (_ => { });
        foreach (var f in Fields) _cells[f] = new FieldCell(this, f);
        foreach (var k in ExtraFields) _extra[k] = new ExtraCell(this, k);
    }

    /// <summary>The track.</summary>
    public TrackItem Item { get; }

    /// <summary>1-based position (the row order is the track order).</summary>
    [ObservableProperty]
    private int number;

    /// <summary>Track title.</summary>
    public FieldCell Title => _cells[CdTextField.Title];

    /// <summary>Track performer.</summary>
    public FieldCell Performer => _cells[CdTextField.Performer];

    /// <summary>Composer.</summary>
    public FieldCell Composer => _cells[CdTextField.Composer];

    /// <summary>Songwriter (lyricist).</summary>
    public FieldCell Songwriter => _cells[CdTextField.Songwriter];

    /// <summary>Arranger.</summary>
    public FieldCell Arranger => _cells[CdTextField.Arranger];

    /// <summary>ISRC (track-only, never inherited).</summary>
    public FieldCell Isrc => _cells[CdTextField.Isrc];

    /// <summary>Year (Extra).</summary>
    public ExtraCell Year => _extra[ExtraKeys.Year];

    /// <summary>Comment (Extra).</summary>
    public ExtraCell Comment => _extra[ExtraKeys.Comment];

    /// <summary>Label (Extra).</summary>
    public ExtraCell Label => _extra[ExtraKeys.Label];

    /// <summary>Cover image path (Extra): the track's own cover; empty inherits the album cover.</summary>
    public ExtraCell Cover => _extra[ExtraKeys.Cover];

    /// <summary>The cover written to this track: own image, else the album cover (null: none; "": removed).</summary>
    public string? EffectiveCover => CoverImage.Effective(_disc, Item);

    /// <summary>The shown cover comes from the album header (drawn grey italic).</summary>
    public bool CoverIsInherited => CoverImage.Own(Item) is null && _disc.Cover is not null;

    /// <summary>File name of the effective cover, a "removed" note, or "".</summary>
    public string CoverName => EffectiveCover switch
    {
        null => "",
        "" => Localizer.Instance["CoverRemovedShort"],
        var path => Path.GetFileName(path),
    };

    /// <summary>Tooltip of the cover cell: full path and where it comes from.</summary>
    public string CoverTip => EffectiveCover switch
    {
        null => Localizer.Instance["CoverNoneTip"],
        "" => Localizer.Instance["CoverRemovedTip"],
        var path when CoverIsInherited => Localizer.Instance.Format("CoverInheritedTip", path),
        var path => path,
    };

    /// <summary>The track has its own cover (the cell's clear button applies).</summary>
    public bool HasOwnCover => CoverImage.Own(Item) is not null;

    /// <summary>Length as m:ss.</summary>
    public string Duration
    {
        get
        {
            var seconds = (long)Math.Round(Item.SourceFrames / 44100.0);
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }

    /// <summary>Source file name.</summary>
    public string Origin => Path.GetFileName(Item.SourcePath);

    /// <summary>Full source path, or a "missing" note.</summary>
    public string OriginTip => Item.IsMissing ? Localizer.Instance.Format("CellMissingFile", Item.SourcePath) : Item.SourcePath;

    /// <summary>The source file could not be found.</summary>
    public bool IsMissing => Item.IsMissing;

    /// <summary>Cell of <paramref name="f"/>.</summary>
    public FieldCell Cell(CdTextField f) => _cells[f];

    /// <summary>Cell of Extra key <paramref name="key"/>.</summary>
    public ExtraCell ExtraCellOf(string key) => _extra[key];

    /// <summary>Effective value: own, else album header (ISRC never inherits).</summary>
    public string? Get(CdTextField f) => InheritableValue.Resolve(Item.Own, _disc.Values, f);

    /// <summary>Own value, null when the row inherits.</summary>
    public string? GetOwn(CdTextField f) => Item.Own.TryGetValue(f, out var v) ? v : null;

    /// <summary>
    /// Sets the own value. Null or "" clears it (<c>Own[f] = null</c>), so the row inherits again. Committing
    /// the inherited text unchanged keeps the row inheriting (unless <paramref name="explicitValue"/>).
    /// A valid ISRC is stored in its 12-character form.
    /// </summary>
    public void Set(CdTextField f, string? value, bool explicitValue = false)
    {
        if (string.IsNullOrEmpty(value))
        {
            SetOwn(f, null);
            return;
        }

        if (!explicitValue && IsInherited(f) && string.Equals(value, Get(f), StringComparison.Ordinal)) return;
        if (f == CdTextField.Isrc && CodeValidation.TryNormalizeIsrc(value, out var isrc)) value = isrc;
        SetOwn(f, value);
    }

    /// <summary>Sets the own value exactly (null = inherit), bypassing the editing rules of <see cref="Set"/>.</summary>
    public void SetOwn(CdTextField f, string? value)
    {
        if (Item.Own.TryGetValue(f, out var old) && old == value) return;
        if (!Item.Own.ContainsKey(f) && value is null) return;
        Item.Own[f] = value;
        _cells[f].Refresh();
        _changed(this);
    }

    /// <summary>The shown value of <paramref name="f"/> comes from the album header.</summary>
    public bool IsInherited(CdTextField f) =>
        !InheritableValue.IsTrackOnly(f) && GetOwn(f) is null && Get(f) is not null;

    /// <summary>The effective value has characters outside the chosen CD-Text charset (they will be transliterated).</summary>
    public bool HasCharsetWarning(CdTextField f) => Get(f) is { } v && Transliterator.ToCharset(v, _asciiOnly()).changed;

    /// <summary>Warning text for the cell of <paramref name="f"/>, or null.</summary>
    public string? WarningFor(CdTextField f)
    {
        var v = Get(f);
        if (string.IsNullOrEmpty(v)) return null;
        if (f == CdTextField.Isrc && !CodeValidation.TryNormalizeIsrc(v, out _)) return Localizer.Instance["CellIsrcInvalid"];
        var (text, changed) = Transliterator.ToCharset(v, _asciiOnly());
        return changed ? Localizer.Instance.Format("CellCharsetWarning", text) : null;
    }

    /// <summary>Extra value, or null.</summary>
    public string? GetExtra(string key) => Item.Extra.TryGetValue(key, out var v) ? v : null;

    /// <summary>Sets an Extra value; null or "" removes it.</summary>
    public void SetExtra(string key, string? value)
    {
        value = string.IsNullOrEmpty(value) ? null : value;
        if (GetExtra(key) == value) return;
        if (value is null) Item.Extra.Remove(key);
        else Item.Extra[key] = value;
        _extra[key].Refresh();
        if (key == ExtraKeys.Cover) RefreshCover();
        _changed(this);
    }

    /// <summary>Re-reads the cover cell (own cover or album cover changed).</summary>
    public void RefreshCover()
    {
        OnPropertyChanged(nameof(EffectiveCover));
        OnPropertyChanged(nameof(CoverIsInherited));
        OnPropertyChanged(nameof(CoverName));
        OnPropertyChanged(nameof(CoverTip));
        OnPropertyChanged(nameof(HasOwnCover));
    }

    /// <summary>Re-reads the source file, length and missing state (after "Locate…").</summary>
    public void NotifySourceChanged()
    {
        OnPropertyChanged(nameof(Origin));
        OnPropertyChanged(nameof(OriginTip));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(Duration));
    }
    /// <summary>Re-reads every cell (album header or settings changed).</summary>
    public void Refresh()
    {
        foreach (var c in _cells.Values) c.Refresh();
        foreach (var c in _extra.Values) c.Refresh();
        RefreshCover();
        OnPropertyChanged(nameof(OriginTip));
    }

    /// <summary>Re-reads the cell of <paramref name="f"/>.</summary>
    public void Refresh(CdTextField f)
    {
        if (_cells.TryGetValue(f, out var c)) c.Refresh();
    }
}
