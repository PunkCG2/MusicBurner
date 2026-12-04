using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MusicBurner.App.ViewModels;
using MusicBurner.App.Views;

namespace MusicBurner.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Opens Options (footer button or a click on the drive status line, spec §9.1).</summary>
    private async void OnOptions(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        using var options = vm.CreateOptions();
        options.AppearanceChanged += (_, _) => (Application.Current as App)?.ApplyAppearance(vm.Settings);
        await new OptionsWindow { DataContext = options }.ShowDialog(this);
    }
}
