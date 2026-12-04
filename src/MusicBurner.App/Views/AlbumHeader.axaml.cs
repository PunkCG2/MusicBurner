using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Album header view (spec §6.1 point 2). DataContext: <see cref="ViewModels.TrackListViewModel"/>.</summary>
public partial class AlbumHeader : UserControl
{
    /// <summary>Creates the header.</summary>
    public AlbumHeader() => AvaloniaXamlLoader.Load(this);
}
