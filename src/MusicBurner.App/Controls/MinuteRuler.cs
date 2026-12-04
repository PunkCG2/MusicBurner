using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MusicBurner.App.Controls;

/// <summary>One ruler mark. <paramref name="Label"/> is null for unlabeled marks; the last tick is the capacity mark.</summary>
public readonly record struct Tick(double Minute, bool Major, string? Label);

/// <summary>
/// Minute scale drawn above the LCD fill bar (spec §6.2, hifi-v3.html): minor marks every 5 min,
/// numbered every 10; Mini CD (≤ 30 min) uses marks every minute, numbered every 4; a final mark at the
/// disc capacity reads "NN min". Marks are half size: minor 2.5 px, major 4.5 px, final 6 px × 2 px.
/// </summary>
public sealed class MinuteRuler : Control
{
    /// <summary>Capacities up to this many minutes use the Mini CD scale.</summary>
    public const double MiniCdMaxMinutes = 30;

    /// <summary>A regular label closer than this to the final mark is hidden.</summary>
    public const double FinalLabelClearanceMinutes = 4;

    private const double MinorHeight = 2.5;
    private const double MajorHeight = 4.5;
    private const double FinalHeight = 6;
    private const double FinalWidth = 2;
    private const double LabelSize = 9;

    /// <summary>Disc capacity in minutes.</summary>
    public static readonly StyledProperty<double> CapacityMinutesProperty =
        AvaloniaProperty.Register<MinuteRuler, double>(nameof(CapacityMinutes), 80);

    /// <summary>Minor mark brush.</summary>
    public static readonly StyledProperty<IBrush?> MinorBrushProperty =
        AvaloniaProperty.Register<MinuteRuler, IBrush?>(nameof(MinorBrush));

    /// <summary>Major (numbered) mark brush.</summary>
    public static readonly StyledProperty<IBrush?> MajorBrushProperty =
        AvaloniaProperty.Register<MinuteRuler, IBrush?>(nameof(MajorBrush));

    /// <summary>Number brush.</summary>
    public static readonly StyledProperty<IBrush?> LabelBrushProperty =
        AvaloniaProperty.Register<MinuteRuler, IBrush?>(nameof(LabelBrush));

    /// <summary>Final (capacity) mark and label brush.</summary>
    public static readonly StyledProperty<IBrush?> FinalBrushProperty =
        AvaloniaProperty.Register<MinuteRuler, IBrush?>(nameof(FinalBrush));

    /// <summary>Label font.</summary>
    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextBlock.FontFamilyProperty.AddOwner<MinuteRuler>();

    static MinuteRuler()
    {
        AffectsRender<MinuteRuler>(CapacityMinutesProperty, MinorBrushProperty, MajorBrushProperty,
                                   LabelBrushProperty, FinalBrushProperty, FontFamilyProperty);
        HeightProperty.OverrideDefaultValue<MinuteRuler>(14);
    }

    /// <inheritdoc cref="CapacityMinutesProperty"/>
    public double CapacityMinutes { get => GetValue(CapacityMinutesProperty); set => SetValue(CapacityMinutesProperty, value); }

    /// <inheritdoc cref="MinorBrushProperty"/>
    public IBrush? MinorBrush { get => GetValue(MinorBrushProperty); set => SetValue(MinorBrushProperty, value); }

    /// <inheritdoc cref="MajorBrushProperty"/>
    public IBrush? MajorBrush { get => GetValue(MajorBrushProperty); set => SetValue(MajorBrushProperty, value); }

    /// <inheritdoc cref="LabelBrushProperty"/>
    public IBrush? LabelBrush { get => GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }

    /// <inheritdoc cref="FinalBrushProperty"/>
    public IBrush? FinalBrush { get => GetValue(FinalBrushProperty); set => SetValue(FinalBrushProperty, value); }

    /// <inheritdoc cref="FontFamilyProperty"/>
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    /// <summary>Marks for a disc of <paramref name="capacityMinutes"/>; the last element is the capacity mark.</summary>
    public static IReadOnlyList<Tick> Ticks(double capacityMinutes)
    {
        if (capacityMinutes <= 0) return [];
        var mini = capacityMinutes <= MiniCdMaxMinutes;
        int minor = mini ? 1 : 5, every = mini ? 4 : 10;
        var ticks = new List<Tick>();
        for (var m = 0; capacityMinutes - m > minor / 2.0; m += minor)
        {
            var major = m % every == 0;
            var label = major && capacityMinutes - m > FinalLabelClearanceMinutes
                ? m.ToString(CultureInfo.InvariantCulture)
                : null;
            ticks.Add(new Tick(m, major, label));
        }

        var whole = (int)Math.Floor(capacityMinutes);
        ticks.Add(new Tick(capacityMinutes, true, $"{whole.ToString(CultureInfo.InvariantCulture)} min"));
        return ticks;
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var cap = CapacityMinutes;
        var ticks = Ticks(cap);
        if (w <= 0 || ticks.Count == 0) return;

        var typeface = new Typeface(FontFamily);
        for (var i = 0; i < ticks.Count; i++)
        {
            var t = ticks[i];
            var final = i == ticks.Count - 1;
            if (final)
            {
                context.FillRectangle(FinalBrush ?? Brushes.White, new Rect(w - FinalWidth, h - FinalHeight, FinalWidth, FinalHeight));
            }
            else
            {
                var x = Math.Min(Math.Round(t.Minute / cap * w), w - 1);
                var th = t.Major ? MajorHeight : MinorHeight;
                context.FillRectangle((t.Major ? MajorBrush : MinorBrush) ?? Brushes.Gray, new Rect(x, h - th, 1, th));
            }

            if (t.Label is null) continue;
            var text = new FormattedText(t.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface,
                                         LabelSize, final ? FinalBrush : LabelBrush);
            if (final) text.SetFontWeight(FontWeight.Bold); // capacity label is bold in the mockup
            var left = final
                ? w - text.Width
                : Math.Max(0, (t.Minute / cap * w) - (text.Width / 2));
            context.DrawText(text, new Point(left, -1));
        }
    }
}
