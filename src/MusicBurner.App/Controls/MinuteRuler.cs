using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Controls;

/// <summary>One ruler mark. <paramref name="Label"/> is null for unlabeled marks; the last tick is the capacity mark.</summary>
public readonly record struct Tick(double Minute, bool Major, string? Label);

/// <summary>
/// Minute scale drawn above the LCD fill bar (spec §6.2, hifi-v3.html): minor marks every 5 min,
/// numbered every 10; Mini CD (see <see cref="DiscScale"/>) uses marks every minute, numbered every 4; a final
/// mark at the disc capacity reads "NN min". A regular label within 5 % of the capacity from the final mark is
/// hidden. Marks are half size: minor 2.5 px, major 4.5 px, final 6 px × 2 px. While a burn or verification runs
/// (<see cref="PercentScale"/>) the same ruler reads 0..100 %: marks every 5 %, numbered every 10, each with its sign
/// ("0%" ... "100%").
/// </summary>
public sealed class MinuteRuler : Control
{
    private const double MinorHeight = 2.5;
    private const double MajorHeight = 4.5;
    private const double FinalHeight = 6;
    private const double FinalWidth = 2;
    private const double LabelSize = 11;
    private const double LabelGap = 4;

    /// <summary>Disc capacity in minutes.</summary>
    public static readonly StyledProperty<double> CapacityMinutesProperty =
        AvaloniaProperty.Register<MinuteRuler, double>(nameof(CapacityMinutes), 80);

    /// <summary>Percent scale (0..100 %) instead of minutes: the bar shows the progress of a burn or verification.</summary>
    public static readonly StyledProperty<bool> PercentScaleProperty =
        AvaloniaProperty.Register<MinuteRuler, bool>(nameof(PercentScale));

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
        AffectsRender<MinuteRuler>(CapacityMinutesProperty, PercentScaleProperty, MinorBrushProperty, MajorBrushProperty,
                                   LabelBrushProperty, FinalBrushProperty, FontFamilyProperty);
        HeightProperty.OverrideDefaultValue<MinuteRuler>(17);
    }

    /// <inheritdoc cref="CapacityMinutesProperty"/>
    public double CapacityMinutes { get => GetValue(CapacityMinutesProperty); set => SetValue(CapacityMinutesProperty, value); }

    /// <inheritdoc cref="PercentScaleProperty"/>
    public bool PercentScale { get => GetValue(PercentScaleProperty); set => SetValue(PercentScaleProperty, value); }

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
        var mini = DiscScale.IsMiniCd(capacityMinutes);
        int minor = mini ? 1 : 5, every = mini ? 4 : 10;
        var clearance = capacityMinutes * DiscScale.FinalLabelClearanceFraction;
        var ticks = new List<Tick>();
        for (var m = 0; capacityMinutes - m > minor / 2.0; m += minor)
        {
            var major = m % every == 0;
            var label = major && capacityMinutes - m > clearance
                ? m.ToString(CultureInfo.InvariantCulture)
                : null;
            ticks.Add(new Tick(m, major, label));
        }

        var whole = (int)Math.Floor(capacityMinutes);
        ticks.Add(new Tick(capacityMinutes, true, $"{whole.ToString(CultureInfo.InvariantCulture)} min"));
        return ticks;
    }

    /// <summary>
    /// Percent marks (0..100): minor every 5, numbered every 10 like an 100-minute disc, every number with its sign
    /// (<c>0%</c>, <c>10%</c> ... final <c>100%</c>); the <see cref="Tick.Minute"/> of each mark holds its percentage.
    /// </summary>
    public static IReadOnlyList<Tick> PercentTicks() =>
        Ticks(100).Select(t => t with { Label = t.Label is null ? null : Percent(t.Minute) }).ToList();

    private static string Percent(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(value)}%");

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var cap = PercentScale ? 100 : CapacityMinutes;
        var ticks = PercentScale ? PercentTicks() : Ticks(cap);
        if (w <= 0 || ticks.Count == 0) return;

        var typeface = new Typeface(FontFamily);
        // Left edge of the right-aligned capacity label: a regular label that would reach it (narrow window,
        // e.g. "70" next to "74 min" at the minimum width) is not drawn.
        var finalText = new FormattedText(ticks[^1].Label!, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                          typeface, LabelSize, FinalBrush);
        finalText.SetFontWeight(FontWeight.Bold);
        var finalLeft = w - finalText.Width - LabelGap;
        // Right edge of the last label drawn: a label that would touch it is skipped (never overlapping text).
        var lastRight = double.NegativeInfinity;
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
            if (final)
            {
                // Capacity label is bold in the mockup.
                context.DrawText(finalText, new Point(w - finalText.Width, -1));
                continue;
            }

            var text = new FormattedText(t.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface,
                                         LabelSize, LabelBrush);
            var left = Math.Max(0, (t.Minute / cap * w) - (text.Width / 2));
            if (left + text.Width > finalLeft || left < lastRight + LabelGap) continue;
            context.DrawText(text, new Point(left, -1));
            lastRight = left + text.Width;
        }
    }
}
