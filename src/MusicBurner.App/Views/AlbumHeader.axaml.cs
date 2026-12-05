using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Views;

/// <summary>Album header view (spec §6.1 point 2). DataContext: <see cref="ViewModels.TrackListViewModel"/>.</summary>
public partial class AlbumHeader : UserControl
{
    private bool _picking;

    /// <summary>Creates the header.</summary>
    public AlbumHeader() => AvaloniaXamlLoader.Load(this);

    private async void OnAddArt(object? sender, RoutedEventArgs e)
    {
        if (_picking || DataContext is not TrackListViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        _picking = true;
        try
        {
            var result = await vm.PickAlbumCoverAsync(Dialogs.ImagePicker(owner));
            await Dialogs.ShowCoverResultAsync(owner, result);
        }
        catch (Exception ex)
        {
            if (owner is MainWindow main) await main.ShowFailureAsync("ProjectActionFailed", ex.Message);
            else Trace.TraceError($"Album art: {ex}");
        }
        finally
        {
            _picking = false;
        }
    }

    private void OnRemoveArt(object? sender, RoutedEventArgs e) => (DataContext as TrackListViewModel)?.RemoveAlbumCover();

    private void OnRestoreArt(object? sender, RoutedEventArgs e) => (DataContext as TrackListViewModel)?.RestoreAlbumCover();
}
