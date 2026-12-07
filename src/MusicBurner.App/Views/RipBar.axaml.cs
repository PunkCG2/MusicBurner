using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Action bar of Rip mode (CD rip design §5.1). DataContext: <see cref="ViewModels.RipViewModel"/>.</summary>
public partial class RipBar : UserControl
{
    /// <summary>Creates the bar.</summary>
    public RipBar() => AvaloniaXamlLoader.Load(this);
}
