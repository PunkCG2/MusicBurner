using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using MusicBurner.App.Localization;
using MusicBurner.App.ViewModels;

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

    /// <summary>Opens the rip logs folder in Explorer (created if missing).</summary>
    private void OnOpenRipLogs(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OptionsViewModel vm) Services.BurnReportStore.OpenFolder(vm.RipLogFolderPath);
    }

    /// <summary>Picks the base folder of rips.</summary>
    private async void OnChooseRipFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OptionsViewModel vm) return;
        var start = Directory.Exists(vm.RipFolder) ? await StorageProvider.TryGetFolderFromPathAsync(vm.RipFolder) : null;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Localizer.Instance["OptionsRipFolderPickTitle"],
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) vm.RipFolder = path;
    }
}
