using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Ungenuity.App.Avalonia.Controls;

/// <summary>
/// Renders a crisp, vertically centered battery glyph whose internal charge bar
/// scales smoothly with <see cref="Percentage"/> (0–100) and shows a charging bolt when active.
/// </summary>
public sealed class BatteryIconControl : Control
{
    public static readonly StyledProperty<double> PercentageProperty =
        AvaloniaProperty.Register<BatteryIconControl, double>(nameof(Percentage), 0.0);

    public static readonly StyledProperty<bool> IsChargingProperty =
        AvaloniaProperty.Register<BatteryIconControl, bool>(nameof(IsCharging), false);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<BatteryIconControl, IBrush?>(nameof(Foreground));

    static BatteryIconControl()
    {
        AffectsRender<BatteryIconControl>(
            PercentageProperty,
            IsChargingProperty,
            ForegroundProperty,
            TextElement.ForegroundProperty);
    }

    public double Percentage
    {
        get => GetValue(PercentageProperty);
        set => SetValue(PercentageProperty, value);
    }

    public bool IsCharging
    {
        get => GetValue(IsChargingProperty);
        set => SetValue(IsChargingProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    internal static double CalculateFillFraction(double percentage)
    {
        if (double.IsNaN(percentage) || double.IsInfinity(percentage))
        {
            return 0.0;
        }

        return Math.Clamp(percentage, 0.0, 100.0) / 100.0;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double width = Bounds.Width;
        double height = Bounds.Height;
        if (width <= 2 || height <= 2)
        {
            return;
        }

        IBrush brush = Foreground
            ?? TextElement.GetForeground(this)
            ?? new SolidColorBrush(Color.Parse("#00E5FF"));

        double strokeWidth = Math.Max(1.2, Math.Min(width, height) * 0.135);
        double halfStroke = strokeWidth / 2.0;
        double capWidth = Math.Max(1.6, width * 0.10);
        double capGap = Math.Max(0.9, width * 0.055);
        double bodyWidth = Math.Max(2.0, width - capWidth - capGap);

        var bodyRect = new RoundedRect(
            new Rect(halfStroke, halfStroke, Math.Max(1.0, bodyWidth - strokeWidth), Math.Max(1.0, height - strokeWidth)),
            Math.Max(1.5, height * 0.22));
        context.DrawRectangle(null, new Pen(brush, strokeWidth), bodyRect);

        double capHeight = Math.Max(2.0, height * 0.44);
        var capRect = new RoundedRect(
            new Rect(width - capWidth, (height - capHeight) / 2.0, capWidth, capHeight),
            0.8);
        context.DrawRectangle(brush, null, capRect);

        double inset = strokeWidth + Math.Max(1.0, height * 0.11);
        double maxFillWidth = bodyWidth - (inset * 2.0);
        double fillHeight = height - (inset * 2.0);
        double fraction = CalculateFillFraction(Percentage);

        if (fraction > 0.0 && maxFillWidth > 0.0 && fillHeight > 0.0)
        {
            double fillWidth = Math.Clamp(maxFillWidth * fraction, Math.Min(1.5, maxFillWidth), maxFillWidth);
            var fillRect = new RoundedRect(new Rect(inset, inset, fillWidth, fillHeight), 0.9);
            context.DrawRectangle(brush, null, fillRect);
        }

        if (IsCharging)
        {
            double cx = bodyWidth * 0.5;
            double cy = height * 0.5;
            double halfH = Math.Max(2.0, height * 0.34);
            double halfW = Math.Max(1.5, bodyWidth * 0.16);

            var bolt = new StreamGeometry();
            using (StreamGeometryContext ctx = bolt.Open())
            {
                ctx.BeginFigure(new Point(cx + (halfW * 0.25), cy - halfH), isFilled: true);
                ctx.LineTo(new Point(cx - halfW, cy + (halfH * 0.10)));
                ctx.LineTo(new Point(cx - (halfW * 0.05), cy + (halfH * 0.10)));
                ctx.LineTo(new Point(cx - (halfW * 0.25), cy + halfH));
                ctx.LineTo(new Point(cx + halfW, cy - (halfH * 0.10)));
                ctx.LineTo(new Point(cx + (halfW * 0.05), cy - (halfH * 0.10)));
                ctx.EndFigure(isClosed: true);
            }

            context.DrawGeometry(
                new SolidColorBrush(Color.Parse("#F8FAFC")),
                new Pen(new SolidColorBrush(Color.Parse("#0A0D15")), 1.0, lineJoin: PenLineJoin.Round),
                bolt);
        }
    }
}
