using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Views;

/// <summary>
/// Read-only Play table (design §5.1). DataContext: <see cref="PlayerViewModel"/>. A double click plays the row; the
/// row classes <c>playing</c> (track being heard) and <c>data</c> (data track) follow the row model.
/// </summary>
public partial class PlayerTrackTable : UserControl
{
    // Rows currently shown and the model each one watches (rows are recycled while scrolling).
    private readonly Dictionary<DataGridRow, PlayerTrackRow> _watched = [];

    /// <summary>Creates the table.</summary>
    public PlayerTrackTable() => AvaloniaXamlLoader.Load(this);

    private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        Unwatch(e.Row);
        if (e.Row.DataContext is PlayerTrackRow item)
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
        if (e.PropertyName is not (nameof(PlayerTrackRow.IsPlaying) or nameof(PlayerTrackRow.IsData))) return;
        foreach (var (row, item) in _watched)
        {
            if (ReferenceEquals(item, sender)) ApplyClasses(row);
        }
    }

    private static void ApplyClasses(DataGridRow row)
    {
        var item = row.DataContext as PlayerTrackRow;
        row.Classes.Set("playing", item?.IsPlaying == true);
        row.Classes.Set("data", item?.IsData == true);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not PlayerViewModel vm) return;
        var row = (e.Source as Control)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        if (row?.DataContext is not PlayerTrackRow item) return;
        vm.PlayRowCommand.Execute(item);
        e.Handled = true;
    }
}
