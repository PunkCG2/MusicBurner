using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace MusicBurner.App.Views;

/// <summary>Options dialog (spec §6.6). DataContext: <see cref="ViewModels.OptionsViewModel"/>.</summary>
public partial class OptionsWindow : Window
{
    /// <summary>Creates the window.</summary>
    public OptionsWindow() => AvaloniaXamlLoader.Load(this);

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Opens the burn reports folder in Explorer (created if missing).</summary>
    private void OnOpenReports(object? sender, RoutedEventArgs e) =>
        Services.BurnReportStore.OpenFolder(Services.AppDataPaths.Reports);
}
