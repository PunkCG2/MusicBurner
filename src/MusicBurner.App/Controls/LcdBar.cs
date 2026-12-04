using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace MusicBurner.App.Controls;

/// <summary>
/// Solid LCD fill bar (spec §6.2). Over capacity the full bar blinks and an end line marks the limit;
/// without a disc the fill is drawn grey.
/// </summary>
public sealed class LcdBar : Control
{
    private const double BarHeight = 10;
    private const double EndLineOverhang = 4;

    /// <summary>Filled fraction in [0, 1].</summary>
    public static readonly StyledProperty<double> FractionProperty =
        AvaloniaProperty.Register<LcdBar, double>(nameof(Fraction));

    /// <summary>Over capacity: full blinking bar plus end line.</summary>
    public static readonly StyledProperty<bool> IsOverProperty =
        AvaloniaProperty.Register<LcdBar, bool>(nameof(IsOver));

    /// <summary>Grey meter (no disc).</summary>
    public static readonly StyledProperty<bool> IsInactiveProperty =
        AvaloniaProperty.Register<LcdBar, bool>(nameof(IsInactive));

    /// <summary>Track background.</summary>
    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<LcdBar, IBrush?>(nameof(TrackBrush));

    /// <summary>Track border.</summary>
    public static readonly StyledProperty<IBrush?> TrackBorderBrushProperty =
        AvaloniaProperty.Register<LcdBar, IBrush?>(nameof(TrackBorderBrush));

    /// <summary>Fill.</summary>
    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<LcdBar, IBrush?>(nameof(FillBrush));

    /// <summary>Glow around the fill.</summary>
    public static readonly StyledProperty<Color> GlowColorProperty =
        AvaloniaProperty.Register<LcdBar, Color>(nameof(GlowColor), Colors.Transparent);

    /// <summary>End line shown when over capacity.</summary>
    public static readonly StyledProperty<IBrush?> EndLineBrushProperty =
        AvaloniaProperty.Register<LcdBar, IBrush?>(nameof(EndLineBrush));

    private static readonly IBrush InactiveFill = new SolidColorBrush(Color.FromRgb(0x5E, 0x5E, 0x5E));

    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _dim;
    private bool _attached;

    static LcdBar()
    {
        AffectsRender<LcdBar>(FractionProperty, IsOverProperty, IsInactiveProperty, TrackBrushProperty,
                              TrackBorderBrushProperty, FillBrushProperty, GlowColorProperty, EndLineBrushProperty);
        HeightProperty.OverrideDefaultValue<LcdBar>(BarHeight + (2 * EndLineOverhang));
    }

    /// <summary>Creates the bar.</summary>
    public LcdBar() => _blink.Tick += (_, _) =>
    {
        _dim = !_dim;
        InvalidateVisual();
    };

    /// <inheritdoc cref="FractionProperty"/>
    public double Fraction { get => GetValue(FractionProperty); set => SetValue(FractionProperty, value); }

    /// <inheritdoc cref="IsOverProperty"/>
    public bool IsOver { get => GetValue(IsOverProperty); set => SetValue(IsOverProperty, value); }

    /// <inheritdoc cref="IsInactiveProperty"/>
    public bool IsInactive { get => GetValue(IsInactiveProperty); set => SetValue(IsInactiveProperty, value); }

    /// <inheritdoc cref="TrackBrushProperty"/>
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    /// <inheritdoc cref="TrackBorderBrushProperty"/>
    public IBrush? TrackBorderBrush { get => GetValue(TrackBorderBrushProperty); set => SetValue(TrackBorderBrushProperty, value); }

    /// <inheritdoc cref="FillBrushProperty"/>
    public IBrush? FillBrush { get => GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }

    /// <inheritdoc cref="GlowColorProperty"/>
    public Color GlowColor { get => GetValue(GlowColorProperty); set => SetValue(GlowColorProperty, value); }

    /// <inheritdoc cref="EndLineBrushProperty"/>
    public IBrush? EndLineBrush { get => GetValue(EndLineBrushProperty); set => SetValue(EndLineBrushProperty, value); }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOverProperty) UpdateBlink();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateBlink();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _blink.Stop();
    }

    private void UpdateBlink()
    {
        _dim = false;
        if (IsOver && _attached) _blink.Start();
        else _blink.Stop();
        InvalidateVisual();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        if (w <= 0) return;
        var top = (Bounds.Height - BarHeight) / 2;
        var track = new Rect(0, top, w, BarHeight);
        context.DrawRectangle(TrackBrush, TrackBorderBrush is null ? null : new Pen(TrackBorderBrush), track.Deflate(0.5));

        var fraction = IsOver ? 1 : Math.Clamp(Fraction, 0, 1);
        if (fraction > 0)
        {
            var fill = new Rect(1, top + 1, (w - 2) * fraction, BarHeight - 2);
            var glow = IsInactive ? default : new BoxShadows(new BoxShadow { Blur = 8, Color = GlowColor });
            using (context.PushOpacity(IsOver && _dim ? 0.35 : 1))
                context.DrawRectangle(IsInactive ? InactiveFill : FillBrush, null, fill, 0, 0, glow);
        }

        if (IsOver)
            context.FillRectangle(EndLineBrush ?? Brushes.White, new Rect(w - 2, top - EndLineOverhang, 2, BarHeight + (2 * EndLineOverhang)));
    }
}
