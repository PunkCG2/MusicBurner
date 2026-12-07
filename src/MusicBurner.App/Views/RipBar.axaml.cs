using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using MusicBurner.App.Localization;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Views;

/// <summary>Action bar of Rip mode (CD rip design §5.1). DataContext: <see cref="RipViewModel"/>.</summary>
public partial class RipBar : UserControl
{
    private bool _picking;

    /// <summary>Creates the bar.</summary>
    public RipBar() => AvaloniaXamlLoader.Load(this);

    /// <summary>"…": chooses the base folder of the rips (saved, like the one in Options).</summary>
    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (_picking || DataContext is not RipViewModel vm || vm.IsRipping || TopLevel.GetTopLevel(this) is not { } top) return;
        _picking = true;
        try
        {
            var start = Directory.Exists(vm.Folder) ? await top.StorageProvider.TryGetFolderFromPathAsync(vm.Folder) : null;
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Localizer.Instance["OptionsRipFolderPickTitle"],
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path && !vm.IsRipping) vm.Folder = path;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Rip folder picker failed: {ex.Message}");
        }
        finally
        {
            _picking = false;
        }
    }
}
