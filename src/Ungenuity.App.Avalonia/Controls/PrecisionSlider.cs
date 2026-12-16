using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Studio precision slider supporting discrete tick detents (0..5) and bipolar center-zero fill (-6..+6 dB).
/// </summary>
[PseudoClasses(":preview-hover")]
public sealed class PrecisionSlider : Slider
{
    public static readonly StyledProperty<bool> IsBipolarProperty =
        AvaloniaProperty.Register<PrecisionSlider, bool>(nameof(IsBipolar));

    public static readonly StyledProperty<double> ZeroValueProperty =
        AvaloniaProperty.Register<PrecisionSlider, double>(nameof(ZeroValue), 0.0);

    public static readonly StyledProperty<bool> ShowDetentTicksProperty =
        AvaloniaProperty.Register<PrecisionSlider, bool>(nameof(ShowDetentTicks), true);

    public static readonly StyledProperty<int> DetentStepCountProperty =
        AvaloniaProperty.Register<PrecisionSlider, int>(nameof(DetentStepCount), 5);

    public static readonly StyledProperty<bool> ForceHoverPreviewProperty =
        AvaloniaProperty.Register<PrecisionSlider, bool>(nameof(ForceHoverPreview));

    static PrecisionSlider()
    {
        ForceHoverPreviewProperty.Changed.AddClassHandler<PrecisionSlider>((x, e) =>
            x.PseudoClasses.Set(":preview-hover", e.GetNewValue<bool>()));
    }

    public bool IsBipolar
    {
        get => GetValue(IsBipolarProperty);
        set => SetValue(IsBipolarProperty, value);
    }

    public double ZeroValue
    {
        get => GetValue(ZeroValueProperty);
        set => SetValue(ZeroValueProperty, value);
    }

    public bool ShowDetentTicks
    {
        get => GetValue(ShowDetentTicksProperty);
        set => SetValue(ShowDetentTicksProperty, value);
    }

    public int DetentStepCount
    {
        get => GetValue(DetentStepCountProperty);
        set => SetValue(DetentStepCountProperty, value);
    }

    public bool ForceHoverPreview
    {
        get => GetValue(ForceHoverPreviewProperty);
        set => SetValue(ForceHoverPreviewProperty, value);
    }
}

/// <summary>
/// Renders the recessed 6px track, Cyan-to-Cobalt standard or bipolar center-zero active fill,
/// discrete detent ticks, and 16px thumb with hover/drag cyan halo.
/// </summary>
public sealed class PrecisionSliderVisual : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, double>(nameof(Value));

    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, double>(nameof(Minimum), 0.0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, double>(nameof(Maximum), 100.0);

    public static readonly StyledProperty<bool> IsBipolarProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, bool>(nameof(IsBipolar));

    public static readonly StyledProperty<double> ZeroValueProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, double>(nameof(ZeroValue), 0.0);

    public static readonly StyledProperty<bool> ShowDetentTicksProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, bool>(nameof(ShowDetentTicks), true);

    public static readonly StyledProperty<int> DetentStepCountProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, int>(nameof(DetentStepCount), 5);

    public static readonly StyledProperty<bool> IsHoveredOrActiveProperty =
        AvaloniaProperty.Register<PrecisionSliderVisual, bool>(nameof(IsHoveredOrActive));

    static PrecisionSliderVisual()
    {
        AffectsRender<PrecisionSliderVisual>(
            ValueProperty,
            MinimumProperty,
            MaximumProperty,
            IsBipolarProperty,
            ZeroValueProperty,
            ShowDetentTicksProperty,
            DetentStepCountProperty,
            IsHoveredOrActiveProperty,
            IsEnabledProperty);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool IsBipolar
    {
        get => GetValue(IsBipolarProperty);
        set => SetValue(IsBipolarProperty, value);
    }

    public double ZeroValue
    {
        get => GetValue(ZeroValueProperty);
        set => SetValue(ZeroValueProperty, value);
    }

    public bool ShowDetentTicks
    {
        get => GetValue(ShowDetentTicksProperty);
        set => SetValue(ShowDetentTicksProperty, value);
    }

    public int DetentStepCount
    {
        get => GetValue(DetentStepCountProperty);
        set => SetValue(DetentStepCountProperty, value);
    }

    public bool IsHoveredOrActive
    {
        get => GetValue(IsHoveredOrActiveProperty);
        set => SetValue(IsHoveredOrActiveProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 20 || height <= 12)
        {
            return;
        }

        const double thumbRadius = 8.0; // 16px diameter crisp thumb
        const double trackHeight = 6.0;
        double left = thumbRadius + 2.0;
        double right = width - thumbRadius - 2.0;
        double span = Math.Max(1.0, right - left);
        double trackY = ShowDetentTicks ? Math.Round(height * 0.40) : Math.Round(height * 0.50);
        double trackTop = trackY - trackHeight / 2.0;

        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double clamped = Math.Clamp(Value, min, max);
        double tVal = (clamped - min) / (max - min);
        double thumbX = left + tVal * span;

        IBrush wellBrush = ResolveBrush("BgGraphWell", Color.Parse("#0C101A"));
        IBrush borderBrush = ResolveBrush("BorderSubtle", Color.Parse("#1E293B"));
        IBrush textMuted = ResolveBrush("TextMuted", Color.Parse("#64748B"));
        IBrush accentCyan = ResolveBrush("AccentPrimary", Color.Parse("#00E5FF"));
        IBrush accentSecondary = ResolveBrush("AccentSecondary", Color.Parse("#0891B2"));
        IBrush thumbFill = IsEnabled
            ? ResolveBrush("TextPrimary", Color.Parse("#F8FAFC"))
            : textMuted;

        // 1. Recessed 6px track
        var trackRect = new RoundedRect(new Rect(left, trackTop, span, trackHeight), trackHeight / 2.0);
        context.DrawRectangle(wellBrush, new Pen(borderBrush, 1.0), trackRect);

        // 2. Active fill (unipolar left-to-thumb OR bipolar center-zero)
        double fillLeft;
        double fillRight;
        if (IsBipolar)
        {
            double tZero = Math.Clamp((ZeroValue - min) / (max - min), 0.0, 1.0);
            double zeroX = left + tZero * span;
            fillLeft = Math.Min(zeroX, thumbX);
            fillRight = Math.Max(zeroX, thumbX);
        }
        else
        {
            fillLeft = left;
            fillRight = thumbX;
        }

        double fillWidth = fillRight - fillLeft;
        if (fillWidth > 1.0)
        {
            IBrush activeBrush = IsEnabled
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#00E5FF"), 0),
                        new GradientStop(Color.Parse("#0284C7"), 1),
                    },
                }
                : new SolidColorBrush(Color.Parse("#334155"));

            var fillRect = new RoundedRect(new Rect(fillLeft, trackTop, fillWidth, trackHeight), trackHeight / 2.0);
            context.DrawRectangle(activeBrush, null, fillRect);
        }

        // 3. Discrete detent tick marks below the track
        if (ShowDetentTicks && DetentStepCount >= 2)
        {
            double tickTop = trackTop + trackHeight + 4.0;
            int count = Math.Clamp(DetentStepCount, 2, 24);
            for (int i = 0; i <= count; i++)
            {
                double x = left + (i / (double)count) * span;
                bool isCenterTick = IsBipolar && count % 2 == 0 && i == count / 2;
                double tickLen = isCenterTick ? 6.0 : 4.0;
                IBrush tickBrush = isCenterTick && IsEnabled ? accentCyan : borderBrush;
                if (!isCenterTick && IsEnabled)
                {
                    tickBrush = textMuted;
                }

                context.DrawLine(new Pen(tickBrush, isCenterTick ? 1.5 : 1.0), new Point(x, tickTop), new Point(x, tickTop + tickLen));
            }
        }

        // 4. Crisp 2px outer ring on hover / active drag + 16px thumb
        var thumbCenter = new Point(thumbX, trackY);
        if (IsHoveredOrActive && IsEnabled)
        {
            context.DrawEllipse(
                new SolidColorBrush(Color.Parse("#1000E5FF")),
                new Pen(accentCyan, 1.75),
                thumbCenter,
                thumbRadius + 2.2,
                thumbRadius + 2.2);
        }

        var thumbStroke = IsEnabled
            ? (IsHoveredOrActive ? accentCyan : accentSecondary)
            : borderBrush;

        context.DrawEllipse(
            thumbFill,
            new Pen(thumbStroke, 2.0),
            thumbCenter,
            thumbRadius,
            thumbRadius);
    }

    private IBrush ResolveBrush(string key, Color fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out object? obj) && obj is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }
}
