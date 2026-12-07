using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Controls;

/// <summary>
/// LCD panel view (spec §6.2). DataContext: <see cref="ViewModels.LcdViewModel"/> (Burn face). In Play mode
/// (<see cref="IsPlayMode"/>) it shows the Play face over <see cref="Player"/> (design §5.1).
/// </summary>
public partial class LcdPanel : UserControl
{
    /// <summary>Play mode model shown by the Play face.</summary>
    public static readonly StyledProperty<PlayerViewModel?> PlayerProperty =
        AvaloniaProperty.Register<LcdPanel, PlayerViewModel?>(nameof(Player));

    /// <summary>Shows the Play face instead of the Burn face.</summary>
    public static readonly StyledProperty<bool> IsPlayModeProperty =
        AvaloniaProperty.Register<LcdPanel, bool>(nameof(IsPlayMode));

    // A drag on the track bar seeks at most this often (each seek restarts the drive's read-ahead).
    private const long SeekThrottleMs = 150;

    private bool _seeking;
    private bool _seekPending; // a drag position skipped by the throttle: sent on release
    private long _lastSeek;

    /// <summary>Creates the panel.</summary>
    public LcdPanel() => AvaloniaXamlLoader.Load(this);

    /// <summary>Play mode model shown by the Play face.</summary>
    public PlayerViewModel? Player
    {
        get => GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>Shows the Play face instead of the Burn face.</summary>
    public bool IsPlayMode
    {
        get => GetValue(IsPlayModeProperty);
        set => SetValue(IsPlayModeProperty, value);
    }

    private void OnCopiesUp(object? sender, TappedEventArgs e) => (DataContext as LcdViewModel)?.IncrementCopies();

    private void OnCopiesDown(object? sender, TappedEventArgs e) => (DataContext as LcdViewModel)?.DecrementCopies();

    private void OnCopiesWheel(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not LcdViewModel lcd || e.Delta.Y == 0) return;
        if (e.Delta.Y > 0) lcd.IncrementCopies();
        else lcd.DecrementCopies();
        e.Handled = true;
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
        if (Player is not { } player || width <= 0) return;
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
