using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MusicBurner.App.ViewModels;
using MusicBurner.App.Views;

namespace MusicBurner.App;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null) _vm.ActionBar.AddRequested -= OnAddRequested;
        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null) _vm.ActionBar.AddRequested += OnAddRequested;
        base.OnDataContextChanged(e);
    }

    /// <summary>"+ Add": pick audio files and append them to the table (spec §6.3).</summary>
    private async void OnAddRequested(object? sender, EventArgs e)
    {
        if (_vm?.Tracks is not { } tracks || tracks.IsImporting || tracks.IsLocked || _picking) return;
        _picking = true;
        try
        {
            var paths = await Dialogs.PickAudioFilesAsync(this);
            if (paths.Count == 0) return;
            // Null: another import is running or a burn started; nothing was added.
            var result = await tracks.ImportAsync(paths);
            if (result is not null) await Dialogs.ShowRejectedAsync(this, result);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Import failed: {ex}");
        }
        finally
        {
            _picking = false;
        }
    }

    private bool _picking;

    /// <summary>Opens Options (footer button or a click on the drive status line, spec §9.1).</summary>
    private async void OnOptions(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        using var options = vm.CreateOptions();
        options.AppearanceChanged += (_, _) => (Application.Current as App)?.ApplyAppearance(vm.Settings);
        await new OptionsWindow { DataContext = options }.ShowDialog(this);
    }
}
