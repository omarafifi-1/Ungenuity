using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Studio horizontal microphone peak meter rendered via DrawingContext.
/// Features a recessed well (#0C101A), smooth Cyan-to-Cobalt fill shifting to Amber near -3 dB / 0 dB,
/// a crisp peak-hold tick, optional dB scale ticks, and a dimmed muted state.
/// </summary>
public sealed class MicLevelMeterControl : Control
{
    private const double PeakHoldDurationMs = 900.0;
    private const double PeakDecayPerUpdate = 3.5;
    private const double HotZoneThresholdPercent = 85.0;

    private static readonly (double Percent, string Label, bool IsHot)[] ScaleMarkers =
    [
        (0.0, "-48", false),
        (25.0, "-24", false),
        (50.0, "-12", false),
        (72.0, "-6", false),
        (85.0, "-3", true),
        (100.0, "0 dB", true),
    ];

    public static readonly StyledProperty<double> LevelProperty =
        AvaloniaProperty.Register<MicLevelMeterControl, double>(nameof(Level));

    public static readonly StyledProperty<double> PeakHoldLevelProperty =
        AvaloniaProperty.Register<MicLevelMeterControl, double>(nameof(PeakHoldLevel), double.NaN);

    public static readonly StyledProperty<bool> IsMutedProperty =
        AvaloniaProperty.Register<MicLevelMeterControl, bool>(nameof(IsMuted));

    public static readonly StyledProperty<bool> ShowScaleTicksProperty =
        AvaloniaProperty.Register<MicLevelMeterControl, bool>(nameof(ShowScaleTicks), true);

    private double _autoPeakHold;
    private DateTime _autoPeakTimestampUtc;

    static MicLevelMeterControl()
    {
        AffectsRender<MicLevelMeterControl>(
            LevelProperty,
            PeakHoldLevelProperty,
            IsMutedProperty,
            ShowScaleTicksProperty,
            IsEnabledProperty);
    }

    public double Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public double PeakHoldLevel
    {
        get => GetValue(PeakHoldLevelProperty);
        set => SetValue(PeakHoldLevelProperty, value);
    }

    public bool IsMuted
    {
        get => GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public bool ShowScaleTicks
    {
        get => GetValue(ShowScaleTicksProperty);
        set => SetValue(ShowScaleTicksProperty, value);
    }

    public double EffectivePeakHoldLevel
    {
        get
        {
            if (IsMuted)
            {
                return 0.0;
            }

            double clampedLevel = Math.Clamp(Level, 0.0, 100.0);
            if (!double.IsNaN(PeakHoldLevel) && !double.IsInfinity(PeakHoldLevel))
            {
                return Math.Clamp(PeakHoldLevel, clampedLevel, 100.0);
            }

            return Math.Clamp(Math.Max(_autoPeakHold, clampedLevel), 0.0, 100.0);
        }
    }

    public Rect GetTrackRect(Size bounds)
    {
        double width = Math.Max(1.0, bounds.Width);
        double trackHeight = ShowScaleTicks
            ? Math.Max(8.0, bounds.Height - 16.0)
            : Math.Max(4.0, bounds.Height);
        return new Rect(0.0, 0.0, width, trackHeight);
    }

    public double LevelToX(double levelPercent, Rect trackRect)
    {
        double fraction = Math.Clamp(levelPercent, 0.0, 100.0) / 100.0;
        return trackRect.Left + fraction * trackRect.Width;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsMutedProperty && change.GetNewValue<bool>())
        {
            _autoPeakHold = 0.0;
            _autoPeakTimestampUtc = DateTime.MinValue;
        }
        else if (change.Property == LevelProperty)
        {
            UpdateAutoPeakHold(Math.Clamp(change.GetNewValue<double>(), 0.0, 100.0));
        }
    }

    private void UpdateAutoPeakHold(double clampedLevel)
    {
        if (IsMuted)
        {
            _autoPeakHold = 0.0;
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (clampedLevel >= _autoPeakHold)
        {
            _autoPeakHold = clampedLevel;
            _autoPeakTimestampUtc = now;
        }
        else if ((now - _autoPeakTimestampUtc).TotalMilliseconds > PeakHoldDurationMs)
        {
            _autoPeakHold = Math.Max(clampedLevel, _autoPeakHold - PeakDecayPerUpdate);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Bounds.Width <= 12.0 || Bounds.Height <= 4.0)
        {
            return;
        }

        Rect trackRect = GetTrackRect(Bounds.Size);
        double cornerRadius = ShowScaleTicks ? 5.0 : Math.Min(4.0, trackRect.Height / 2.0);
        var roundedTrack = new RoundedRect(trackRect, cornerRadius);

        IBrush wellBrush = ResolveBrush("BgGraphWell", Color.Parse("#0C101A"));
        IBrush borderBrush = ResolveBrush("BorderSubtle", Color.Parse("#1E293B"));
        IBrush textMuted = ResolveBrush("TextMuted", Color.Parse("#64748B"));
        IBrush accentCyan = ResolveBrush("AccentPrimary", Color.Parse("#00E5FF"));
        IBrush statusWarning = ResolveBrush("StatusWarning", Color.Parse("#F59E0B"));

        bool isDimmed = IsMuted || !IsEnabled;

        // 1. Recessed meter well
        using (context.PushOpacity(isDimmed ? 0.62 : 1.0))
        {
            context.DrawRectangle(wellBrush, new Pen(borderBrush, 1.0), roundedTrack);
        }

        // 2. Subtle internal dB guide ticks inside the well
        Rect innerRect = trackRect.Deflate(1.0);
        if (innerRect.Width > 8.0 && innerRect.Height > 4.0)
        {
            var tickPen = new Pen(new SolidColorBrush(Color.Parse(isDimmed ? "#141C2B" : "#1A2436")), 1.0);
            for (int i = 1; i < ScaleMarkers.Length - 1; i++)
            {
                double tx = LevelToX(ScaleMarkers[i].Percent, innerRect);
                context.DrawLine(tickPen, new Point(tx, innerRect.Top + 1.5), new Point(tx, innerRect.Bottom - 1.5));
            }
        }

        // 3. Active level fill bar (clipped to current level, full-track gradient so amber aligns at -3 dB..0 dB)
        double clampedLevel = isDimmed ? 0.0 : Math.Clamp(Level, 0.0, 100.0);
        if (clampedLevel > 0.25 && innerRect.Width > 4.0)
        {
            double fillWidth = Math.Clamp(clampedLevel / 100.0, 0.0, 1.0) * innerRect.Width;
            var clipRect = new Rect(innerRect.Left, innerRect.Top, fillWidth, innerRect.Height);

            IBrush meterBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1.0, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#0284C7"), 0.00),
                    new GradientStop(Color.Parse("#0891B2"), 0.52),
                    new GradientStop(Color.Parse("#00E5FF"), 0.78),
                    new GradientStop(Color.Parse("#F59E0B"), 0.86),
                    new GradientStop(Color.Parse("#F59E0B"), 1.00),
                },
            };

            using (context.PushClip(new RoundedRect(innerRect, Math.Max(2.0, cornerRadius - 1.0))))
            using (context.PushClip(clipRect))
            {
                context.DrawRectangle(meterBrush, null, innerRect);
            }
        }
        else if (isDimmed && Math.Clamp(Level, 0.0, 100.0) > 0.25 && innerRect.Width > 4.0)
        {
            // Muted fallback bar in subdued slate when Level is still non-zero
            double fillWidth = Math.Clamp(Level / 100.0, 0.0, 1.0) * innerRect.Width;
            var mutedBarRect = new RoundedRect(
                new Rect(innerRect.Left, innerRect.Top, fillWidth, innerRect.Height),
                Math.Max(2.0, cornerRadius - 1.0));
            context.DrawRectangle(new SolidColorBrush(Color.Parse("#334155")), null, mutedBarRect);
        }

        // 4. Peak-hold tick indicator
        double effectivePeak = EffectivePeakHoldLevel;
        if (!isDimmed && effectivePeak > 1.0 && innerRect.Width > 6.0)
        {
            double peakX = Math.Clamp(
                LevelToX(effectivePeak, innerRect),
                innerRect.Left + 2.0,
                innerRect.Right - 2.0);
            bool isHotPeak = effectivePeak >= HotZoneThresholdPercent;
            IBrush peakBrush = isHotPeak ? statusWarning : accentCyan;
            Color peakGlow = isHotPeak ? Color.Parse("#38F59E0B") : Color.Parse("#3800E5FF");

            var glowRect = new RoundedRect(
                new Rect(peakX - 2.5, innerRect.Top + 1.0, 5.0, Math.Max(2.0, innerRect.Height - 2.0)),
                1.5);
            context.DrawRectangle(new SolidColorBrush(peakGlow), null, glowRect);

            var tickRect = new RoundedRect(
                new Rect(peakX - 1.25, innerRect.Top + 1.5, 2.5, Math.Max(2.0, innerRect.Height - 3.0)),
                1.0);
            context.DrawRectangle(peakBrush, null, tickRect);
        }

        // 5. Optional JetBrains Mono dB scale labels underneath
        if (ShowScaleTicks)
        {
            FontFamily monoFont = ResolveFont("FontMono", FontFamily.Default);
            var scaleTypeface = new Typeface(monoFont, FontStyle.Normal, FontWeight.Medium);
            IBrush hotLabelBrush = isDimmed ? textMuted : statusWarning;

            for (int i = 0; i < ScaleMarkers.Length; i++)
            {
                (double percent, string label, bool isHot) = ScaleMarkers[i];
                var ft = new FormattedText(
                    label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    scaleTypeface,
                    9.5,
                    isHot ? hotLabelBrush : textMuted);

                double anchorX = LevelToX(percent, trackRect);
                double drawX = i == 0
                    ? trackRect.Left
                    : i == ScaleMarkers.Length - 1
                        ? trackRect.Right - ft.Width
                        : Math.Clamp(anchorX - ft.Width / 2.0, trackRect.Left, trackRect.Right - ft.Width);

                context.DrawText(ft, new Point(drawX, trackRect.Bottom + 3.5));
            }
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
