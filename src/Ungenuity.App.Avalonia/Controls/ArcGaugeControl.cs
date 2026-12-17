using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Custom 240-degree Cyan-to-Cobalt arc gauge with JetBrains Mono tabular center readout.
/// Supports Normal, Warning/Muted (Amber), and Disabled states as well as pointer drag adjustment.
/// </summary>
public sealed class ArcGaugeControl : Control
{
    private const double StartAngleDeg = 145.0;
    private const double SweepTotalDeg = 250.0;

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ArcGaugeControl, double>(nameof(Value), 72.0);

    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<ArcGaugeControl, double>(nameof(Minimum), 0.0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<ArcGaugeControl, double>(nameof(Maximum), 100.0);

    public static readonly StyledProperty<bool> IsWarningStateProperty =
        AvaloniaProperty.Register<ArcGaugeControl, bool>(nameof(IsWarningState));

    public static readonly StyledProperty<string?> UnitSuffixProperty =
        AvaloniaProperty.Register<ArcGaugeControl, string?>(nameof(UnitSuffix), "%");

    public static readonly StyledProperty<string?> CenterTextOverrideProperty =
        AvaloniaProperty.Register<ArcGaugeControl, string?>(nameof(CenterTextOverride));

    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<ArcGaugeControl, string?>(nameof(Caption));

    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<ArcGaugeControl, double>(nameof(StrokeWidth), 6.0);

    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<ArcGaugeControl, bool>(nameof(IsReadOnly));

    private bool _isDragging;

    static ArcGaugeControl()
    {
        AffectsRender<ArcGaugeControl>(
            ValueProperty,
            MinimumProperty,
            MaximumProperty,
            IsWarningStateProperty,
            UnitSuffixProperty,
            CenterTextOverrideProperty,
            CaptionProperty,
            StrokeWidthProperty,
            IsReadOnlyProperty,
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

    public bool IsWarningState
    {
        get => GetValue(IsWarningStateProperty);
        set => SetValue(IsWarningStateProperty, value);
    }

    public string? UnitSuffix
    {
        get => GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    public string? CenterTextOverride
    {
        get => GetValue(CenterTextOverrideProperty);
        set => SetValue(CenterTextOverrideProperty, value);
    }

    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public double StrokeWidth
    {
        get => GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public bool IsReadOnly
    {
        get => GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsReadOnlyProperty && change.GetNewValue<bool>())
        {
            _isDragging = false;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsReadOnly || !IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isDragging = true;
        e.Pointer.Capture(this);
        UpdateValueFromPointer(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsReadOnly || !_isDragging || !IsEnabled)
        {
            return;
        }

        UpdateValueFromPointer(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void UpdateValueFromPointer(Point point)
    {
        double centerX = Bounds.Width / 2.0;
        double centerY = Bounds.Height / 2.0;
        double angle = Math.Atan2(point.Y - centerY, point.X - centerX) * 180.0 / Math.PI;
        if (angle < 0)
        {
            angle += 360.0;
        }

        // Normalize relative to StartAngleDeg (145 -> 0, 395 -> 250)
        double rel = angle - StartAngleDeg;
        if (rel < -55.0)
        {
            rel += 360.0;
        }

        double fraction = Math.Clamp(rel / SweepTotalDeg, 0.0, 1.0);
        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        Value = Math.Round(min + fraction * (max - min));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 24)
        {
            return;
        }

        double stroke = Math.Clamp(StrokeWidth, 3.5, size * 0.08);
        double radius = (size - stroke * 2.0 - 8.0) / 2.0;
        var center = new Point(Bounds.Width / 2.0, Bounds.Height / 2.0 + size * 0.04);

        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double fraction = Math.Clamp((Value - min) / (max - min), 0.0, 1.0);

        // 1. Background recessed track arc
        var trackBrush = ResolveBrush("BgCardElevated", Color.Parse("#181F2E"));
        var trackBorder = ResolveBrush("BorderSubtle", Color.Parse("#1E293B"));
        Geometry trackArc = CreateArcGeometry(center, radius, StartAngleDeg, SweepTotalDeg);
        context.DrawGeometry(null, new Pen(trackBorder, stroke + 1.5, lineCap: PenLineCap.Round), trackArc);
        context.DrawGeometry(null, new Pen(trackBrush, stroke, lineCap: PenLineCap.Round), trackArc);

        // 2. Active arc (Cyan-to-Cobalt, Warning Amber, or Disabled Slate)
        double activeSweep = SweepTotalDeg * fraction;
        if (activeSweep > 0.5)
        {
            Geometry activeArc = CreateArcGeometry(center, radius, StartAngleDeg, activeSweep);

            IBrush activeBrush;
            Color glowColor;
            if (!IsEnabled)
            {
                activeBrush = new SolidColorBrush(Color.Parse("#334155"));
                glowColor = Colors.Transparent;
            }
            else if (IsWarningState)
            {
                activeBrush = ResolveBrush("StatusWarning", Color.Parse("#F59E0B"));
                glowColor = Color.Parse("#2AF59E0B");
            }
            else
            {
                activeBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.15, 0.85, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.85, 0.15, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#0284C7"), 0.0),
                        new GradientStop(Color.Parse("#00E5FF"), 1.0),
                    },
                };
                glowColor = Color.Parse("#2A00E5FF");
            }

            if (glowColor.A > 0)
            {
                context.DrawGeometry(null, new Pen(new SolidColorBrush(glowColor), stroke + 2.5, lineCap: PenLineCap.Round), activeArc);
            }

            context.DrawGeometry(null, new Pen(activeBrush, stroke, lineCap: PenLineCap.Round), activeArc);

            // Crisp endpoint highlight dot
            if (IsEnabled)
            {
                double endRad = (StartAngleDeg + activeSweep) * Math.PI / 180.0;
                var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));
                Color dotColor = IsWarningState ? Color.Parse("#FDE68A") : Color.Parse("#E0F2FE");
                context.DrawEllipse(new SolidColorBrush(dotColor), null, endPt, stroke * 0.28, stroke * 0.28);
            }
        }

        // 3. Center JetBrains Mono tabular readout
        string text = !string.IsNullOrEmpty(CenterTextOverride)
            ? CenterTextOverride
            : !IsEnabled
                ? "--"
                : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(Value):0}{UnitSuffix}");

        IBrush textBrush;
        if (!IsEnabled)
        {
            textBrush = ResolveBrush("TextMuted", Color.Parse("#64748B"));
        }
        else if (IsWarningState)
        {
            textBrush = ResolveBrush("StatusWarning", Color.Parse("#F59E0B"));
        }
        else
        {
            textBrush = ResolveBrush("TextPrimary", Color.Parse("#F8FAFC"));
        }

        FontFamily monoFont = ResolveFont("FontMono", FontFamily.Default);
        FontFamily uiFont = ResolveFont("FontUi", FontFamily.Default);

        double mainFontSize = Math.Clamp(size * 0.195, 13.0, 24.0);
        if (text.Length >= 5)
        {
            mainFontSize *= 0.64;
        }

        var typeface = new Typeface(monoFont, FontStyle.Normal, FontWeight.Bold);
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            mainFontSize,
            textBrush);

        double textY = string.IsNullOrEmpty(Caption)
            ? center.Y - formatted.Height / 2.0
            : center.Y - formatted.Height * 0.72;
        context.DrawText(formatted, new Point(center.X - formatted.Width / 2.0, textY));

        if (!string.IsNullOrEmpty(Caption))
        {
            IBrush captionBrush = ResolveBrush("TextSecondary", Color.Parse("#94A3B8"));
            var captionText = new FormattedText(
                Caption.ToUpperInvariant(),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(uiFont, FontStyle.Normal, FontWeight.SemiBold),
                Math.Clamp(size * 0.085, 8.0, 9.5),
                captionBrush);
            context.DrawText(captionText, new Point(center.X - captionText.Width / 2.0, textY + formatted.Height + 3.5));
        }
    }

    private static Geometry CreateArcGeometry(Point center, double radius, double startDeg, double sweepDeg)
    {
        double clampedSweep = Math.Clamp(sweepDeg, 0.1, 359.9);
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + clampedSweep) * Math.PI / 180.0;

        var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

        var geom = new StreamGeometry();
        using StreamGeometryContext ctx = geom.Open();
        ctx.BeginFigure(startPt, isFilled: false);
        ctx.ArcTo(
            endPt,
            new Size(radius, radius),
            rotationAngle: 0.0,
            isLargeArc: clampedSweep > 180.0,
            sweepDirection: SweepDirection.Clockwise);
        ctx.EndFigure(isClosed: false);
        return geom;
    }

    private IBrush ResolveBrush(string key, Color fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out object? obj) && obj is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }

    private FontFamily ResolveFont(string key, FontFamily fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out object? obj) && obj is FontFamily font)
        {
            return font;
        }

        return fallback;
    }
}
