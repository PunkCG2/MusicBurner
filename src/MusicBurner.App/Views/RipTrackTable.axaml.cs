using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Views;

/// <summary>
/// Track table of Rip mode (CD rip design §5.1). DataContext: <see cref="RipViewModel"/>. The row class <c>data</c>
/// (data track, dimmed) follows the row model.
/// </summary>
public partial class RipTrackTable : UserControl
{
    // Rows currently shown and the model each one watches (rows are recycled while scrolling).
    private readonly Dictionary<DataGridRow, RipTrackRow> _watched = [];

    /// <summary>Creates the table.</summary>
    public RipTrackTable() => AvaloniaXamlLoader.Load(this);

    private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        Unwatch(e.Row);
        if (e.Row.DataContext is RipTrackRow item)
        {
            _watched[e.Row] = item;
            item.PropertyChanged += OnItemChanged;
        }

        ApplyClasses(e.Row);
    }

    private void OnUnloadingRow(object? sender, DataGridRowEventArgs e) => Unwatch(e.Row);

    private void Unwatch(DataGridRow row)
    {
        if (_watched.Remove(row, out var item)) item.PropertyChanged -= OnItemChanged;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RipTrackRow.IsData)) return;
        foreach (var (row, item) in _watched)
        {
            if (ReferenceEquals(item, sender)) ApplyClasses(row);
        }
    }

    private static void ApplyClasses(DataGridRow row) =>
        row.Classes.Set("data", (row.DataContext as RipTrackRow)?.IsData == true);
}
