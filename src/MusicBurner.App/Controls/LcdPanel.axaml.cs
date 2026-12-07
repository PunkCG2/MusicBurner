using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using MusicBurner.App.Localization;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Controls;

/// <summary>
/// LCD panel view (spec §6.2). DataContext: <see cref="ViewModels.LcdViewModel"/> (Burn face). In Rip mode
/// (<see cref="LcdViewModel.IsRipFace"/>) it shows the Rip face over <see cref="LcdViewModel.RipFace"/>. In Play mode
/// (<see cref="LcdViewModel.IsPlayFace"/>) it shows the Play face over <see cref="LcdViewModel.PlayFace"/> (design §5.1).
/// </summary>
public partial class LcdPanel : UserControl
{
    // A drag on the track bar seeks at most this often (each seek restarts the drive's read-ahead).
    private const long SeekThrottleMs = 150;

    private bool _pickingFolder;
    private bool _seeking;
    private bool _seekPending; // a drag position skipped by the throttle: sent on release
    private long _lastSeek;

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

    // ---- Rip face: "…" chooses the base folder of the rips (saved, like the one in Options) ----

    private async void OnChooseRipFolder(object? sender, RoutedEventArgs e)
    {
        if (_pickingFolder || (DataContext as LcdViewModel)?.RipFace is not { } vm || vm.IsRipping
            || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        _pickingFolder = true;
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
            _pickingFolder = false;
        }
    }

    // ---- Play face: click or drag on the track bar (design §5.1) ----

    private void OnSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control bar || !e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed) return;
        _seeking = true;
        e.Pointer.Capture(bar);
        Seek(bar, e, force: true);
        e.Handled = true;
    }

    private void OnSeekMoved(object? sender, PointerEventArgs e)
    {
        if (_seeking && sender is Control bar) Seek(bar, e, force: false);
    }

    private void OnSeekReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_seeking || sender is not Control bar) return;
        if (_seekPending) Seek(bar, e, force: true);
        _seeking = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnSeekCaptureLost(object? sender, PointerCaptureLostEventArgs e) => _seeking = false;

    private void Seek(Control bar, PointerEventArgs e, bool force)
    {
        var width = bar.Bounds.Width;
        if ((DataContext as LcdViewModel)?.PlayFace is not { } player || width <= 0) return;
        var now = Environment.TickCount64;
        if (!force && now - _lastSeek < SeekThrottleMs)
        {
            _seekPending = true;
            return;
        }

        _seekPending = false;
        _lastSeek = now;
        player.SeekToFraction(Math.Clamp(e.GetPosition(bar).X / width, 0, 1));
    }
}
