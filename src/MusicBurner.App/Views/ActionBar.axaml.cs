using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Action bar view. DataContext: <see cref="ViewModels.ActionBarViewModel"/>.</summary>
public partial class ActionBar : UserControl
{
    /// <summary>Creates the bar.</summary>
    public ActionBar() => AvaloniaXamlLoader.Load(this);
}
