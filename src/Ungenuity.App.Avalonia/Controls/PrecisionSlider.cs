using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Input;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Studio precision slider supporting discrete tick detents (0..5) and bipolar center-zero fill (-6..+6 dB).
/// Uses a single shared geometry model for both rendering and pointer hit-testing.
/// </summary>
[PseudoClasses(":preview-hover", ":dragging")]
public sealed class PrecisionSlider : Slider
{
    public const double ThumbRadius = 8.0;
    public const double TrackInset = ThumbRadius + 2.0;
    public const double TrackHeight = 6.0;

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

    private bool _isDragging;
    private double _dragOffsetX;

    static PrecisionSlider()
    {
        ForceHoverPreviewProperty.Changed.AddClassHandler<PrecisionSlider>((x, e) =>
            x.PseudoClasses.Set(":preview-hover", e.GetNewValue<bool>()));

        AffectsRender<PrecisionSlider>(
            ValueProperty,
            MinimumProperty,
            MaximumProperty,
            IsBipolarProperty,
            ZeroValueProperty,
            ShowDetentTicksProperty,
            DetentStepCountProperty,
            ForceHoverPreviewProperty,
            IsPointerOverProperty,
            IsEnabledProperty);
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

    public (double TrackStart, double TrackEnd, double TrackY) GetTrackGeometry(Size bounds)
    {
        double trackStart = TrackInset;
        double trackEnd = Math.Max(trackStart + 1.0, bounds.Width - TrackInset);
        double trackY = ShowDetentTicks ? Math.Round(bounds.Height * 0.40) : Math.Round(bounds.Height * 0.50);
        return (trackStart, trackEnd, trackY);
    }

    public double ValueToPosition(double value) => ValueToPosition(value, Bounds.Size);

    public double ValueToPosition(double value, Size bounds)
    {
        (double trackStart, double trackEnd, _) = GetTrackGeometry(bounds);
        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double clamped = Math.Clamp(value, min, max);
        double t = (clamped - min) / (max - min);
        return trackStart + t * (trackEnd - trackStart);
    }

    public Point ValueToPoint(double value, Size bounds)
    {
        (_, _, double trackY) = GetTrackGeometry(bounds);
        return new Point(ValueToPosition(value, bounds), trackY);
    }

    public double PositionToValue(Point point, bool applySnap = true) =>
        PositionToValue(point.X, Bounds.Size, applySnap);

    public double PositionToValue(Point point, Size bounds, bool applySnap = true) =>
        PositionToValue(point.X, bounds, applySnap);

    public double PositionToValue(double x, Size bounds, bool applySnap = true)
    {
        (double trackStart, double trackEnd, _) = GetTrackGeometry(bounds);
        double span = Math.Max(1.0, trackEnd - trackStart);
        double t = Math.Clamp((x - trackStart) / span, 0.0, 1.0);
        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double raw = min + t * (max - min);
        return applySnap ? SnapValue(raw) : raw;
    }

    internal double SnapValue(double raw)
    {
        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double clamped = Math.Clamp(raw, min, max);

        if (IsSnapToTickEnabled && TickFrequency > 0.0)
        {
            double stepIndex = Math.Round((clamped - min) / TickFrequency, MidpointRounding.AwayFromZero);
            double snapped = Math.Round(min + stepIndex * TickFrequency, 6);
            return Math.Clamp(snapped, min, max);
        }

        return clamped;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            base.OnPointerPressed(e);
            return;
        }

        Focus();

        Point pos = e.GetPosition(this);
        double thumbX = ValueToPosition(Value, Bounds.Size);
        if (Math.Abs(pos.X - thumbX) <= ThumbRadius + 4.0)
        {
            _dragOffsetX = pos.X - thumbX;
        }
        else
        {
            _dragOffsetX = 0.0;
            double next = PositionToValue(pos.X, Bounds.Size);
            if (Math.Abs(Value - next) > 1e-9)
            {
                Value = next;
            }
        }

        _isDragging = true;
        PseudoClasses.Set(":dragging", true);
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_isDragging || !IsEnabled)
        {
            base.OnPointerMoved(e);
            return;
        }

        Point pos = e.GetPosition(this);
        double next = PositionToValue(pos.X - _dragOffsetX, Bounds.Size);
        if (Math.Abs(Value - next) > 1e-9)
        {
            Value = next;
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_isDragging)
        {
            EndDrag(e.Pointer);
            e.Handled = true;
            return;
        }

        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_isDragging)
        {
            EndDrag(pointer: null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!IsEnabled || Math.Abs(e.Delta.Y) < 1e-6)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        double min = Minimum;
        double max = Maximum <= min ? min + 1.0 : Maximum;
        double step = IsSnapToTickEnabled && TickFrequency > 0.0
            ? TickFrequency
            : SmallChange > 0.0
                ? SmallChange
                : (max - min) / 20.0;

        double direction = e.Delta.Y > 0 ? 1.0 : -1.0;
        double next = SnapValue(Value + direction * step);
        if (Math.Abs(Value - next) > 1e-9)
        {
            Value = next;
        }

        e.Handled = true;
    }

    private void EndDrag(IPointer? pointer)
    {
        _isDragging = false;
        _dragOffsetX = 0.0;
        PseudoClasses.Set(":dragging", false);
        if (pointer is not null && ReferenceEquals(pointer.Captured, this))
        {
            pointer.Capture(null);
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= TrackInset * 2.0 || height <= 12.0)
        {
            return;
        }

        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        (double left, double right, double trackY) = GetTrackGeometry(Bounds.Size);
        double span = Math.Max(1.0, right - left);
        double trackTop = trackY - TrackHeight / 2.0;

        double thumbX = ValueToPosition(Value, Bounds.Size);

        IBrush wellBrush = ResolveBrush("BgGraphWell", Color.Parse("#0C101A"));
        IBrush borderBrush = ResolveBrush("BorderSubtle", Color.Parse("#1E293B"));
        IBrush textMuted = ResolveBrush("TextMuted", Color.Parse("#64748B"));
        IBrush accentCyan = ResolveBrush("AccentPrimary", Color.Parse("#00E5FF"));
        IBrush accentSecondary = ResolveBrush("AccentSecondary", Color.Parse("#0891B2"));
        IBrush thumbFill = IsEnabled
            ? ResolveBrush("TextPrimary", Color.Parse("#F8FAFC"))
            : textMuted;

        // 1. Recessed 6px track
        var trackRect = new RoundedRect(new Rect(left, trackTop, span, TrackHeight), TrackHeight / 2.0);
        context.DrawRectangle(wellBrush, new Pen(borderBrush, 1.0), trackRect);

        // 2. Active fill (unipolar left-to-thumb OR bipolar center-zero)
        double fillLeft;
        double fillRight;
        if (IsBipolar)
        {
            double zeroX = ValueToPosition(ZeroValue, Bounds.Size);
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

            var fillRect = new RoundedRect(new Rect(fillLeft, trackTop, fillWidth, TrackHeight), TrackHeight / 2.0);
            context.DrawRectangle(activeBrush, null, fillRect);
        }

        // 3. Discrete detent tick marks below the track
        if (ShowDetentTicks && DetentStepCount >= 2)
        {
            double tickTop = trackTop + TrackHeight + 4.0;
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

        // 4. Crisp outer ring on hover / active drag + 16px thumb
        bool isHoveredOrActive = IsPointerOver || _isDragging || ForceHoverPreview;
        var thumbCenter = new Point(thumbX, trackY);
        if (isHoveredOrActive && IsEnabled)
        {
            context.DrawEllipse(
                new SolidColorBrush(Color.Parse("#1000E5FF")),
                new Pen(accentCyan, 1.75),
                thumbCenter,
                ThumbRadius + 2.2,
                ThumbRadius + 2.2);
        }

        IBrush thumbStroke = IsEnabled
            ? (isHoveredOrActive ? accentCyan : accentSecondary)
            : borderBrush;

        context.DrawEllipse(
            thumbFill,
            new Pen(thumbStroke, 2.0),
            thumbCenter,
            ThumbRadius,
            ThumbRadius);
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
