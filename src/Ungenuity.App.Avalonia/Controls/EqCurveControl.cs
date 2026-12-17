using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Interactive logarithmic 10-band parametric EQ canvas using DrawingContext.
/// Supports smooth monotone cubic spline rendering, gradient area fill, draggable band nodes,
/// hover/active readouts, and a muted flat-line state when bypassed.
/// </summary>
public sealed class EqCurveControl : Control
{
    private const double MinDb = -12.0;
    private const double MaxDb = 12.0;
    private const double MinFreqHz = 24.0;
    private const double MaxFreqHz = 20000.0;

    private static readonly double[] HorizontalGridDb = [12.0, 6.0, 0.0, -6.0, -12.0];

    public static readonly StyledProperty<IEnumerable<EqBandViewModel>?> BandsProperty =
        AvaloniaProperty.Register<EqCurveControl, IEnumerable<EqBandViewModel>?>(nameof(Bands));

    public static readonly StyledProperty<bool> IsBypassedProperty =
        AvaloniaProperty.Register<EqCurveControl, bool>(nameof(IsBypassed));

    public static readonly StyledProperty<bool> ShowBypassOverlayPillProperty =
        AvaloniaProperty.Register<EqCurveControl, bool>(nameof(ShowBypassOverlayPill), true);

    public static readonly StyledProperty<bool> ShowFrequencyLabelsProperty =
        AvaloniaProperty.Register<EqCurveControl, bool>(nameof(ShowFrequencyLabels), true);

    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<EqCurveControl, bool>(nameof(IsReadOnly));

    private readonly List<EqBandViewModel> _subscribedBands = [];
    private INotifyCollectionChanged? _subscribedCollection;
    private int _hoveredBandIndex = -1;
    private int _draggingBandIndex = -1;

    static EqCurveControl()
    {
        AffectsRender<EqCurveControl>(
            BandsProperty,
            IsBypassedProperty,
            ShowBypassOverlayPillProperty,
            ShowFrequencyLabelsProperty,
            IsReadOnlyProperty,
            IsEnabledProperty);
    }

    public IEnumerable<EqBandViewModel>? Bands
    {
        get => GetValue(BandsProperty);
        set => SetValue(BandsProperty, value);
    }

    public bool IsBypassed
    {
        get => GetValue(IsBypassedProperty);
        set => SetValue(IsBypassedProperty, value);
    }

    public bool ShowBypassOverlayPill
    {
        get => GetValue(ShowBypassOverlayPillProperty);
        set => SetValue(ShowBypassOverlayPillProperty, value);
    }

    public bool ShowFrequencyLabels
    {
        get => GetValue(ShowFrequencyLabelsProperty);
        set => SetValue(ShowFrequencyLabelsProperty, value);
    }

    public bool IsReadOnly
    {
        get => GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BandsProperty)
        {
            RewireBandSubscriptions();
            InvalidateVisual();
        }
        else if (change.Property == IsReadOnlyProperty && change.GetNewValue<bool>())
        {
            _hoveredBandIndex = -1;
            _draggingBandIndex = -1;
            ClearValue(CursorProperty);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ClearSubscriptions();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsReadOnly || !IsEnabled || IsBypassed || _subscribedBands.Count == 0)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        Rect plot = GetPlotRect();

        if (_draggingBandIndex >= 0 && _draggingBandIndex < _subscribedBands.Count)
        {
            double db = YToDb(pos.Y, plot);
            double snapped = Math.Round(db * 2.0, MidpointRounding.AwayFromZero) / 2.0;
            _subscribedBands[_draggingBandIndex].GainDb = Math.Clamp(snapped, MinDb, MaxDb);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        int hit = HitTestNode(pos, plot);
        if (hit != _hoveredBandIndex)
        {
            _hoveredBandIndex = hit;
            Cursor = hit >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoveredBandIndex != -1)
        {
            _hoveredBandIndex = -1;
            if (_draggingBandIndex < 0)
            {
                Cursor = Cursor.Default;
            }
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsReadOnly || !IsEnabled || IsBypassed || _subscribedBands.Count == 0)
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        Rect plot = GetPlotRect();
        int hit = HitTestNode(e.GetPosition(this), plot);
        if (hit < 0)
        {
            return;
        }

        if (e.ClickCount >= 2)
        {
            _subscribedBands[hit].GainDb = 0.0;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _draggingBandIndex = hit;
        _hoveredBandIndex = hit;
        Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (IsReadOnly)
        {
            return;
        }

        if (_draggingBandIndex >= 0)
        {
            _draggingBandIndex = -1;
            Cursor = _hoveredBandIndex >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            e.Pointer.Capture(null);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Bounds.Width <= 60 || Bounds.Height <= 40)
        {
            return;
        }

        IBrush wellBrush = ResolveBrush("BgGraphWell", Color.Parse("#0C101A"));
        IBrush borderBrush = ResolveBrush("BorderSubtle", Color.Parse("#1E293B"));
        IBrush textMuted = ResolveBrush("TextMuted", Color.Parse("#64748B"));
        IBrush textSecondary = ResolveBrush("TextSecondary", Color.Parse("#94A3B8"));
        IBrush accentCyan = ResolveBrush("AccentPrimary", Color.Parse("#00E5FF"));
        IBrush textPrimary = ResolveBrush("TextPrimary", Color.Parse("#F8FAFC"));

        FontFamily monoFont = ResolveFont("FontMono", FontFamily.Default);
        var tickTypeface = new Typeface(monoFont, FontStyle.Normal, FontWeight.Medium);

        // Recessed graph well
        var wellRect = new RoundedRect(new Rect(0, 0, Bounds.Width, Bounds.Height), 8.0);
        context.DrawRectangle(wellBrush, new Pen(borderBrush, 1.0), wellRect);

        Rect plot = GetPlotRect();
        if (plot.Width <= 20 || plot.Height <= 20)
        {
            return;
        }

        // 1. Horizontal dB Gridlines & Labels
        var gridPen = new Pen(new SolidColorBrush(Color.Parse("#182234")), 1.0);
        var zeroPen = new Pen(new SolidColorBrush(Color.Parse("#29374E")), 1.25);
        IBrush axisTickBrush = new SolidColorBrush(Color.Parse("#BF94A3B8"));

        foreach (double db in HorizontalGridDb)
        {
            double y = DbToY(db, plot);
            bool isZero = Math.Abs(db) < 0.01;
            context.DrawLine(isZero ? zeroPen : gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            string label = db > 0 ? $"+{db:0}" : $"{db:0}";
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tickTypeface, 10.5, axisTickBrush);
            context.DrawText(ft, new Point(plot.Left - ft.Width - 7.0, y - ft.Height / 2.0));
        }

        var bands = _subscribedBands;
        if (bands.Count == 0)
        {
            return;
        }

        // 2. Logarithmic Vertical Frequency Gridlines & Labels
        for (int i = 0; i < bands.Count; i++)
        {
            double x = FreqToX(bands[i].FrequencyHz, plot);
            context.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

            if (ShowFrequencyLabels)
            {
                var freqText = new FormattedText(
                    bands[i].ShortFrequencyLabel,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    tickTypeface,
                    10.5,
                    axisTickBrush);

                double labelX = Math.Clamp(x - freqText.Width / 2.0, plot.Left, plot.Right - freqText.Width);
                context.DrawText(freqText, new Point(labelX, plot.Bottom + 5.0));
            }
        }

        // Compute plotted band points
        var activePoints = new Point[bands.Count];
        var zeroPoints = new Point[bands.Count];
        double zeroY = DbToY(0.0, plot);
        for (int i = 0; i < bands.Count; i++)
        {
            double x = FreqToX(bands[i].FrequencyHz, plot);
            activePoints[i] = new Point(x, DbToY(bands[i].GainDb, plot));
            zeroPoints[i] = new Point(x, zeroY);
        }

        if (IsBypassed)
        {
            // Faint ghost curve showing stored EQ profile behind muted flat line
            Geometry ghostCurve = BuildSmoothCurveGeometry(activePoints, plot, closeToBottom: false);
            context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#2B3B54")), 1.5, new DashStyle([4, 4], 0)), ghostCurve);

            // Flat muted 0 dB line
            var mutedLineBrush = textMuted;
            context.DrawLine(new Pen(mutedLineBrush, 2.2), new Point(plot.Left, zeroY), new Point(plot.Right, zeroY));

            for (int i = 0; i < zeroPoints.Length; i++)
            {
                context.DrawEllipse(wellBrush, new Pen(mutedLineBrush, 1.5), zeroPoints[i], 4.0, 4.0);
            }

            if (ShowBypassOverlayPill)
            {
                DrawBypassPill(context, plot, monoFont);
            }
            return;
        }

        // 3. Soft vertical area fill under smooth composite curve (clipped to plot)
        using (context.PushClip(plot))
        {
            Geometry fillGeom = BuildSmoothCurveGeometry(activePoints, plot, closeToBottom: true);
            IBrush fillBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#3D00E5FF"), 0.0),
                    new GradientStop(Color.Parse("#1A0284C7"), 0.58),
                    new GradientStop(Color.Parse("#020284C7"), 1.0),
                },
            };
            context.DrawGeometry(fillBrush, null, fillGeom);

            Geometry strokeGeom = BuildSmoothCurveGeometry(activePoints, plot, closeToBottom: false);
            IBrush strokeGradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1.0, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#0284C7"), 0.0),
                    new GradientStop(Color.Parse("#00E5FF"), 0.45),
                    new GradientStop(Color.Parse("#00E5FF"), 0.75),
                    new GradientStop(Color.Parse("#0284C7"), 1.0),
                },
            };

            // Soft cyan under-glow + crisp 2.5px composite curve
            context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#3000E5FF")), 6.0, lineCap: PenLineCap.Round), strokeGeom);
            context.DrawGeometry(null, new Pen(strokeGradient, 2.5, lineCap: PenLineCap.Round), strokeGeom);
        }

        // 4. Band nodes (interactive hover/drag in editor mode, compact static dots when read-only)
        for (int i = 0; i < activePoints.Length; i++)
        {
            bool isFocused = !IsReadOnly && (i == _hoveredBandIndex || i == _draggingBandIndex);
            double nodeRadius = IsReadOnly ? 3.5 : (isFocused ? 6.0 : 4.5);

            if (isFocused)
            {
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#3300E5FF")), null, activePoints[i], 10.5, 10.5);
            }

            context.DrawEllipse(
                isFocused ? textPrimary : accentCyan,
                new Pen(isFocused ? accentCyan : new SolidColorBrush(Color.Parse("#0C101A")), IsReadOnly ? 1.5 : 2.0),
                activePoints[i],
                nodeRadius,
                nodeRadius);
        }

        // 5. Tooltip readout badge for hovered or dragged node
        int activeNode = IsReadOnly ? -1 : (_draggingBandIndex >= 0 ? _draggingBandIndex : _hoveredBandIndex);
        if (activeNode >= 0 && activeNode < bands.Count)
        {
            EqBandViewModel band = bands[activeNode];
            Point pt = activePoints[activeNode];
            string badge = $"{band.FrequencyLabel}  {band.GainLabel}";
            var badgeText = new FormattedText(badge, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tickTypeface, 10.5, textPrimary);

            double padX = 8.0;
            double padY = 4.0;
            double boxW = badgeText.Width + padX * 2.0;
            double boxH = badgeText.Height + padY * 2.0;
            double boxX = Math.Clamp(pt.X - boxW / 2.0, plot.Left + 4.0, plot.Right - boxW - 4.0);
            double boxY = pt.Y - boxH - 12.0;
            if (boxY < plot.Top + 4.0)
            {
                boxY = pt.Y + 12.0;
            }

            var boxRect = new RoundedRect(new Rect(boxX, boxY, boxW, boxH), 6.0);
            context.DrawRectangle(ResolveBrush("BgCardElevated", Color.Parse("#181F2E")), new Pen(accentCyan, 1.0), boxRect);
            context.DrawText(badgeText, new Point(boxX + padX, boxY + padY));
        }
    }

    private void DrawBypassPill(DrawingContext context, Rect plot, FontFamily monoFont)
    {
        IBrush warningTint = ResolveBrush("StatusWarningTint", Color.Parse("#1AF59E0B"));
        IBrush warningBorder = ResolveBrush("StatusWarningBorder", Color.Parse("#66F59E0B"));
        IBrush warningText = ResolveBrush("StatusWarning", Color.Parse("#F59E0B"));

        var pillText = new FormattedText(
            "EQ BYPASSED · FLAT 0.0 dB",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(monoFont, FontStyle.Normal, FontWeight.SemiBold),
            10.0,
            warningText);

        double padX = 10.0;
        double padY = 4.0;
        double pillW = pillText.Width + padX * 2.0;
        double pillH = pillText.Height + padY * 2.0;
        double pillX = plot.Right - pillW - 6.0;
        double pillY = plot.Top + 6.0;

        context.DrawRectangle(warningTint, new Pen(warningBorder, 1.0), new RoundedRect(new Rect(pillX, pillY, pillW, pillH), 999.0));
        context.DrawText(pillText, new Point(pillX + padX, pillY + padY));
    }

    private static Geometry BuildSmoothCurveGeometry(Point[] points, Rect plot, bool closeToBottom)
    {
        // Extend curve cleanly to left & right plot edges
        var extended = new Point[points.Length + 2];
        extended[0] = new Point(plot.Left, points[0].Y);
        Array.Copy(points, 0, extended, 1, points.Length);
        extended[^1] = new Point(plot.Right, points[^1].Y);

        int n = extended.Length;
        var tangents = ComputeMonotoneTangents(extended);

        var geom = new StreamGeometry();
        using StreamGeometryContext ctx = geom.Open();

        if (closeToBottom)
        {
            ctx.BeginFigure(new Point(extended[0].X, plot.Bottom), isFilled: true);
            ctx.LineTo(extended[0]);
        }
        else
        {
            ctx.BeginFigure(extended[0], isFilled: false);
        }

        for (int i = 0; i < n - 1; i++)
        {
            Point p0 = extended[i];
            Point p1 = extended[i + 1];
            double dx = (p1.X - p0.X) / 3.0;
            var c1 = new Point(p0.X + dx, Math.Clamp(p0.Y + tangents[i] * dx, plot.Top, plot.Bottom));
            var c2 = new Point(p1.X - dx, Math.Clamp(p1.Y - tangents[i + 1] * dx, plot.Top, plot.Bottom));
            ctx.CubicBezierTo(c1, c2, p1);
        }

        if (closeToBottom)
        {
            ctx.LineTo(new Point(extended[^1].X, plot.Bottom));
            ctx.EndFigure(isClosed: true);
        }
        else
        {
            ctx.EndFigure(isClosed: false);
        }

        return geom;
    }

    private static double[] ComputeMonotoneTangents(Point[] pts)
    {
        int n = pts.Length;
        var d = new double[n - 1];
        var m = new double[n];

        for (int i = 0; i < n - 1; i++)
        {
            double dx = pts[i + 1].X - pts[i].X;
            d[i] = Math.Abs(dx) < 1e-6 ? 0.0 : (pts[i + 1].Y - pts[i].Y) / dx;
        }

        m[0] = d[0];
        for (int i = 1; i < n - 1; i++)
        {
            if (d[i - 1] * d[i] <= 0.0)
            {
                m[i] = 0.0;
            }
            else
            {
                m[i] = (d[i - 1] + d[i]) * 0.5;
            }
        }
        m[n - 1] = d[n - 2];

        // Fritsch-Carlson overshoot guard
        for (int i = 0; i < n - 1; i++)
        {
            if (Math.Abs(d[i]) < 1e-6)
            {
                m[i] = 0.0;
                m[i + 1] = 0.0;
                continue;
            }

            double a = m[i] / d[i];
            double b = m[i + 1] / d[i];
            double sq = a * a + b * b;
            if (sq > 9.0)
            {
                double tau = 3.0 / Math.Sqrt(sq);
                m[i] = tau * a * d[i];
                m[i + 1] = tau * b * d[i];
            }
        }

        return m;
    }

    private Rect GetPlotRect()
    {
        const double leftMargin = 36.0;
        const double rightMargin = 14.0;
        const double topMargin = 12.0;
        double bottomMargin = ShowFrequencyLabels ? 26.0 : 12.0;
        return new Rect(
            leftMargin,
            topMargin,
            Math.Max(1.0, Bounds.Width - leftMargin - rightMargin),
            Math.Max(1.0, Bounds.Height - topMargin - bottomMargin));
    }

    private static double FreqToX(double freqHz, Rect plot)
    {
        double logMin = Math.Log10(MinFreqHz);
        double logMax = Math.Log10(MaxFreqHz);
        double t = (Math.Log10(Math.Clamp(freqHz, MinFreqHz, MaxFreqHz)) - logMin) / (logMax - logMin);
        return plot.Left + t * plot.Width;
    }

    private static double DbToY(double db, Rect plot)
    {
        double t = (Math.Clamp(db, MinDb, MaxDb) - MinDb) / (MaxDb - MinDb);
        return plot.Bottom - t * plot.Height;
    }

    private static double YToDb(double y, Rect plot)
    {
        double t = 1.0 - Math.Clamp((y - plot.Top) / plot.Height, 0.0, 1.0);
        return MinDb + t * (MaxDb - MinDb);
    }

    private int HitTestNode(Point pos, Rect plot)
    {
        int best = -1;
        double bestDistSq = 15.0 * 15.0;
        for (int i = 0; i < _subscribedBands.Count; i++)
        {
            double x = FreqToX(_subscribedBands[i].FrequencyHz, plot);
            double y = DbToY(_subscribedBands[i].GainDb, plot);
            double dx = pos.X - x;
            double dy = pos.Y - y;
            double distSq = dx * dx + dy * dy;
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                best = i;
            }
        }

        return best;
    }

    private void RewireBandSubscriptions()
    {
        ClearSubscriptions();
        if (Bands is null)
        {
            return;
        }

        if (Bands is INotifyCollectionChanged ncc)
        {
            _subscribedCollection = ncc;
            ncc.CollectionChanged += OnBandsCollectionChanged;
        }

        foreach (EqBandViewModel band in Bands)
        {
            _subscribedBands.Add(band);
            band.PropertyChanged += OnBandPropertyChanged;
        }
    }

    private void ClearSubscriptions()
    {
        if (_subscribedCollection is not null)
        {
            _subscribedCollection.CollectionChanged -= OnBandsCollectionChanged;
            _subscribedCollection = null;
        }

        foreach (EqBandViewModel band in _subscribedBands)
        {
            band.PropertyChanged -= OnBandPropertyChanged;
        }

        _subscribedBands.Clear();
    }

    private void OnBandsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RewireBandSubscriptions();
        InvalidateVisual();
    }

    private void OnBandPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EqBandViewModel.GainDb) or null)
        {
            InvalidateVisual();
        }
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
