using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Album header of Rip mode (CD rip design §5.1). DataContext: <see cref="ViewModels.RipViewModel"/>.</summary>
public partial class RipHeader : UserControl
{
    /// <summary>Creates the header.</summary>
    public RipHeader() => AvaloniaXamlLoader.Load(this);
}
