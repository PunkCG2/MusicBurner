using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MusicBurner.App.Localization;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;

namespace MusicBurner.App.Views;

/// <summary>
/// Track table view (spec §6.3). DataContext: <see cref="TrackListViewModel"/>. Handles cell commits, the
/// fill/apply/clear context menu and Ctrl+D, Delete, dropping files/folders and dragging rows by "#".
/// </summary>
public partial class TrackTable : UserControl
{
    private const string ExtraPrefix = "x:";

    /// <summary>In-process drag format carrying the dragged row.</summary>
    private static readonly DataFormat<TrackRowViewModel> RowFormat =
        DataFormat.CreateInProcessFormat<TrackRowViewModel>("MusicBurner.TrackRow");

    private TrackListViewModel? _vm;
    private bool _editing;
    private PointerPressedEventArgs? _gripPress;
    private TrackRowViewModel? _gripRow;
    private Point _gripStart;

    /// <summary>Creates the view.</summary>
    public TrackTable()
    {
        InitializeComponent();
        Table.BeginningEdit += (_, _) => _editing = true;
        Table.CellEditEnded += (_, _) => _editing = false;
        Table.PreparingCellForEdit += OnPreparingCellForEdit;
        Table.CellEditEnding += OnCellEditEnding;
        Table.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        Table.AddHandler(TextInputEvent, OnGridTextInput, RoutingStrategies.Tunnel);
        Table.AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel);
        RowMenu.Opening += OnMenuOpening;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as TrackListViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ApplyExtraVisibility();
        base.OnDataContextChanged(e);
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrackListViewModel.ExtraVisible)) ApplyExtraVisibility();
    }

    /// <summary>Shows the Extra columns (lyricist, arranger, ISRC, year, comment, label, cover) per the toggle.</summary>
    private void ApplyExtraVisibility()
    {
        var extra = _vm?.ExtraVisible ?? false;
        foreach (var c in Table.Columns)
        {
            if (c.Tag is string tag && IsExtraColumn(tag)) c.IsVisible = extra;
        }
    }

    private static bool IsExtraColumn(string tag) =>
        tag.StartsWith(ExtraPrefix, StringComparison.Ordinal)
        || tag is nameof(CdTextField.Songwriter) or nameof(CdTextField.Arranger) or nameof(CdTextField.Isrc);

    private List<TrackRowViewModel> Selection => Table.SelectedItems.OfType<TrackRowViewModel>().ToList();

    // ---- Cell editing ---------------------------------------------------------------------------------

    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is not TextBox tb) return;
        // Typing on a selected cell starts the edit with that character (spreadsheet behaviour); F2 or a
        // double-click starts it with the current text selected.
        var typed = _typedText;
        _typedText = null;
        if (typed is not null) tb.Text = typed;
        Prepare();
        if (!tb.IsAttachedToVisualTree()) tb.AttachedToVisualTree += OnAttached;

        void OnAttached(object? s, VisualTreeAttachmentEventArgs a)
        {
            tb.AttachedToVisualTree -= OnAttached;
            Prepare();
        }

        void Prepare()
        {
            tb.Focus();
            if (typed is null) tb.SelectAll();
            else tb.CaretIndex = tb.Text?.Length ?? 0;
        }
    }

    private string? _typedText;

    private bool _swallowSpace;

    private void OnGridTextInput(object? sender, TextInputEventArgs e)
    {
        // A space that already started the edit (see OnGridKeyDown) must not be typed twice.
        if (_swallowSpace && e.Text == " ")
        {
            _swallowSpace = false;
            e.Handled = true;
            return;
        }

        _swallowSpace = false;
        if (_editing || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if (TryBeginTypedEdit(e.Text)) e.Handled = true;
    }

    /// <summary>Starts editing the current cell with <paramref name="text"/> as its new content.</summary>
    private bool TryBeginTypedEdit(string text)
    {
        if (_vm is null || _vm.IsLocked) return false;
        if (Table.CurrentColumn is not { Tag: string, IsReadOnly: false } || Table.SelectedItem is null) return false;
        _typedText = text;
        if (Table.BeginEdit()) return true;
        _typedText = null;
        return false;
    }

    private static void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.EditingElement is not TextBox tb || e.Row.DataContext is not TrackRowViewModel row) return;
        if (e.Column.Tag is not string tag) return;
        if (tag.StartsWith(ExtraPrefix, StringComparison.Ordinal)) row.SetExtra(tag[ExtraPrefix.Length..], tb.Text);
        else if (Enum.TryParse<CdTextField>(tag, out var f)) row.Set(f, tb.Text);
    }

    // ---- Context menu and shortcuts ---------------------------------------------------------------------

    /// <summary>Column target of fill/apply/clear: a CD-Text field, an Extra key, or neither.</summary>
    private (CdTextField? Field, string? Extra, string Header) Target()
    {
        var col = Table.CurrentColumn;
        var header = Localizer.Instance[col?.Tag is string t ? HeaderKey(t) : "ColTitle"];
        return col?.Tag switch
        {
            string s when s.StartsWith(ExtraPrefix, StringComparison.Ordinal) => (null, s[ExtraPrefix.Length..], header),
            string s when Enum.TryParse<CdTextField>(s, out var f) => (f, null, header),
            _ => (null, null, header),
        };
    }

    private static string HeaderKey(string tag) => "Col" + (tag.StartsWith(ExtraPrefix, StringComparison.Ordinal) ? tag[ExtraPrefix.Length..] : tag);

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        var (field, extra, header) = Target();
        var sel = Selection;
        var hasField = (field is not null || extra is not null) && _vm is { IsLocked: false } && sel.Count > 0;
        FillDownItem.IsEnabled = hasField && sel.Count > 1;
        ApplyItem.Header = Localizer.Instance.Format("MenuApplyToSelection", header);
        ApplyItem.IsEnabled = hasField;
        ClearItem.IsEnabled = hasField;
        CopyPerformerItem.IsEnabled = _vm is { IsLocked: false } && sel.Count > 0
                                      && !string.IsNullOrEmpty(_vm.Header.Get(CdTextField.Performer));
        RemoveItem.IsEnabled = _vm is { IsLocked: false } && sel.Count > 0;
        // "Locate…" relinks a track whose source file is missing (spec §11.3).
        LocateItem.IsVisible = sel.Count == 1 && sel[0].IsMissing;
        LocateItem.IsEnabled = _vm is { IsLocked: false };
    }

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Table).Properties.IsRightButtonPressed || e.Source is not Control src) return;
        // Right-click targets the clicked column; it keeps a multi-selection that contains the clicked row.
        if (DataGridColumn.GetColumnContainingElement(src) is { } col) Table.CurrentColumn = col;
        if (DataGridRow.GetRowContainingElement(src)?.DataContext is TrackRowViewModel row && !Table.SelectedItems.Contains(row))
        {
            Table.SelectedItem = row;
        }
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        // TextInput follows its KeyDown immediately: a pending swallow only applies to the space just pressed.
        _swallowSpace = false;
        if (_editing || _vm is null || _vm.IsLocked) return;
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None)
        {
            // The grid uses Space for selection, so it never reaches TextInput: start the edit with a space here.
            if (TryBeginTypedEdit(" "))
            {
                _swallowSpace = true;
                e.Handled = true;
            }
        }
        else if (e.Key == Key.D && e.KeyModifiers == KeyModifiers.Control)
        {
            FillDown();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            _vm.Remove(Selection);
            e.Handled = true;
        }
    }

    private void FillDown()
    {
        if (_vm is null) return;
        var (field, extra, _) = Target();
        if (field is { } f) _vm.FillDown(f, Selection);
        else if (extra is not null) _vm.FillDown(extra, Selection);
    }

    private void OnFillDown(object? sender, RoutedEventArgs e) => FillDown();

    private bool _prompting;

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _prompting || TopLevel.GetTopLevel(this) is not Window owner) return;
        var (field, extra, header) = Target();
        var sel = Selection;
        if (sel.Count == 0 || (field is null && extra is null)) return;
        _prompting = true;
        try
        {
            var initial = field is { } f0 ? sel[0].Get(f0) ?? "" : sel[0].GetExtra(extra!) ?? "";
            var loc = Localizer.Instance;
            var value = await Dialogs.PromptAsync(owner, loc["PromptApplyTitle"], loc.Format("PromptApplyLabel", header, sel.Count), initial);
            if (value is null || _vm.IsLocked) return;
            if (field is { } f) _vm.ApplyToSelection(f, value, sel);
            else _vm.ApplyToSelection(extra!, value, sel);
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ProjectActionFailed", ex);
        }
        finally
        {
            _prompting = false;
        }
    }

    private void OnCopyPerformer(object? sender, RoutedEventArgs e) => _vm?.CopyAlbumPerformer(Selection);

    private void OnClear(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var (field, extra, _) = Target();
        if (field is { } f) _vm.Clear(f, Selection);
        else if (extra is not null) _vm.Clear(extra, Selection);
    }

    private async void OnLocate(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _prompting || Selection is not [{ IsMissing: true } row] || TopLevel.GetTopLevel(this) is not Window owner) return;
        _prompting = true;
        try
        {
            var loc = Localizer.Instance;
            var path = await Dialogs.PickAudioFileAsync(owner, loc.Format("LocateTitle", row.Origin));
            if (path is null || _vm.IsLocked) return;
            try
            {
                await _vm.RelinkAsync(row, path);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                await Dialogs.ShowMessageAsync(owner, loc.Format("LocateTitle", row.Origin), loc["LocateError"], ex.Message);
            }
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ProjectActionFailed", ex);
        }
        finally
        {
            _prompting = false;
        }
    }
    private void OnRemove(object? sender, RoutedEventArgs e) => _vm?.Remove(Selection);

    // ---- Cover cell ---------------------------------------------------------------------------------------

    private async void OnPickCover(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _prompting || (sender as Control)?.DataContext is not TrackRowViewModel row
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        _prompting = true;
        try
        {
            var result = await _vm.PickTrackCoverAsync(row, Dialogs.ImagePicker(owner));
            await Dialogs.ShowCoverResultAsync(owner, result);
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ProjectActionFailed", ex);
        }
        finally
        {
            _prompting = false;
        }
    }

    private void OnClearCover(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && (sender as Control)?.DataContext is TrackRowViewModel row) _vm.ClearTrackCover(row);
    }

    // ---- Row drag (reorder) -------------------------------------------------------------------------------

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || _vm.IsLocked || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _gripPress = e;
        _gripRow = (sender as Control)?.DataContext as TrackRowViewModel;
        _gripStart = e.GetPosition(this);
    }

    private async void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_gripPress is null || _gripRow is null) return;
        var d = e.GetPosition(this) - _gripStart;
        if (Math.Abs(d.X) + Math.Abs(d.Y) < 5) return;

        var press = _gripPress;
        var row = _gripRow;
        _gripPress = null;
        _gripRow = null;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(RowFormat, row));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Row drag failed: {ex}");
        }
    }

    /// <summary>Tells the user (message dialog in the main window) that an action failed; also logged.</summary>
    private async Task ShowFailureAsync(string messageKey, Exception ex)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow main) await main.ShowFailureAsync(messageKey, ex.Message);
        else Trace.TraceError($"{messageKey}: {ex}");
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        _gripPress = null;
        _gripRow = null;
    }

    // ---- Drop: rows (reorder) and files/folders (import) ----------------------------------------------------

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_vm is null || _vm.IsLocked) e.DragEffects = DragDropEffects.None;
        else if (e.DataTransfer.Contains(RowFormat)) e.DragEffects = DragDropEffects.Move;
        else if (e.DataTransfer.Contains(DataFormat.File)) e.DragEffects = DragDropEffects.Copy;
        else e.DragEffects = DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_vm is null || _vm.IsLocked) return;

        if (e.DataTransfer.TryGetValue(RowFormat) is { } dragged)
        {
            var from = _vm.Rows.IndexOf(dragged);
            var target = (e.Source as Control) is { } src && DataGridRow.GetRowContainingElement(src)?.DataContext is TrackRowViewModel over
                ? _vm.Rows.IndexOf(over)
                : _vm.Rows.Count - 1;
            if (from >= 0 && target >= 0)
            {
                _vm.Move(from, target);
                Table.SelectedItem = dragged;
            }

            return;
        }

        try
        {
            var paths = Dialogs.LocalPaths(e.DataTransfer.TryGetFiles());
            if (paths.Count == 0 || _vm.IsImporting) return;
            // Null: another import is running or a burn started; nothing was added.
            var result = await _vm.ImportAsync(paths);
            if (result is not null && TopLevel.GetTopLevel(this) is Window owner) await Dialogs.ShowRejectedAsync(owner, result);
        }
        catch (Exception ex)
        {
            await ShowFailureAsync("ImportFailed", ex);
        }
    }
}
