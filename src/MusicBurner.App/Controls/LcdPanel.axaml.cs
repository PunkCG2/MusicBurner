using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Controls;

/// <summary>LCD panel view (spec §6.2). DataContext: <see cref="ViewModels.LcdViewModel"/>.</summary>
public partial class LcdPanel : UserControl
{
    /// <summary>Creates the panel.</summary>
    public LcdPanel() => AvaloniaXamlLoader.Load(this);

    private void OnCopiesUp(object? sender, TappedEventArgs e) => (DataContext as LcdViewModel)?.IncrementCopies();

    private void OnCopiesDown(object? sender, TappedEventArgs e) => (DataContext as LcdViewModel)?.DecrementCopies();

    private void OnCopiesWheel(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not LcdViewModel lcd || e.Delta.Y == 0) return;
        if (e.Delta.Y > 0) lcd.IncrementCopies();
        else lcd.DecrementCopies();
        e.Handled = true;
    }
}
