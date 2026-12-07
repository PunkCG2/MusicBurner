using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Play mode action bar (transport, scans, eject). DataContext: <see cref="ViewModels.PlayerViewModel"/>.</summary>
public partial class PlayerBar : UserControl
{
    /// <summary>Creates the bar.</summary>
    public PlayerBar() => AvaloniaXamlLoader.Load(this);
}
