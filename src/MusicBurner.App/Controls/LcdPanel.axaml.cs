using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Controls;

/// <summary>LCD panel view (spec §6.2). DataContext: <see cref="ViewModels.LcdViewModel"/>.</summary>
public partial class LcdPanel : UserControl
{
    /// <summary>Creates the panel.</summary>
    public LcdPanel() => AvaloniaXamlLoader.Load(this);
}
