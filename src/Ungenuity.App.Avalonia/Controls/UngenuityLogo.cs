using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Ungenuity.App.Avalonia.Controls;

public enum UngenuityLogoVariant
{
    FullColor,
    AppIcon,
    MonochromeTray,
}

/// <summary>
/// Renders the vectorized Ungenuity brand mark ("U" headphones + center waveform)
/// in either full-color Cyber Cyan / Cobalt gradient or simplified 3-bar monochrome for tray icons.
/// </summary>
public sealed class UngenuityLogo : Control
{
    public static readonly StyledProperty<UngenuityLogoVariant> VariantProperty =
        AvaloniaProperty.Register<UngenuityLogo, UngenuityLogoVariant>(
            nameof(Variant),
            UngenuityLogoVariant.FullColor);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<UngenuityLogo, IBrush?>(
            nameof(Foreground));

    static UngenuityLogo()
    {
        AffectsRender<UngenuityLogo>(VariantProperty, ForegroundProperty);
    }

    public UngenuityLogoVariant Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0)
        {
            return;
        }

        double offsetX = (Bounds.Width - size) / 2.0;
        double offsetY = (Bounds.Height - size) / 2.0;

        using (context.PushTransform(Matrix.CreateTranslation(offsetX, offsetY)))
        {
            if (Variant == UngenuityLogoVariant.MonochromeTray)
            {
                RenderMonochrome(context, size);
                return;
            }

            if (Variant == UngenuityLogoVariant.AppIcon)
            {
                RenderAppIconTile(context, size);
                double inset = size * 0.12;
                using (context.PushTransform(Matrix.CreateTranslation(inset, inset)))
                {
                    RenderFullColorMark(context, size - inset * 2.0);
                }
                return;
            }

            RenderFullColorMark(context, size);
        }
    }

    private void RenderAppIconTile(DrawingContext context, double size)
    {
        double radius = size * 0.22;
        double strokeWidth = Math.Max(1.0, size * 0.015);
        double halfStroke = strokeWidth / 2.0;
        var rect = new RoundedRect(
            new Rect(halfStroke, halfStroke, Math.Max(0, size - strokeWidth), Math.Max(0, size - strokeWidth)),
            Math.Max(0, radius - halfStroke));
        IBrush tileBrush = ResolveBrush("BrandIconTileBrush", Color.Parse("#141B29"));
        IBrush borderBrush = ResolveBrush("BorderSubtleHover", Color.Parse("#2B384E"));
        context.DrawRectangle(tileBrush, new Pen(borderBrush, strokeWidth), rect);

        // Subtle cyan halo behind mark inside the app tile
        var glowBrush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.45, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.45, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#2800E5FF"), 0.0),
                new GradientStop(Color.Parse("#0000E5FF"), 1.0),
            },
        };
        context.DrawEllipse(glowBrush, null, new Point(size * 0.5, size * 0.5), size * 0.42, size * 0.42);
    }

    private void RenderFullColorMark(DrawingContext context, double size)
    {
        double scale = size / 64.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            IBrush archBrush = ResolveBrush("BrandArchBrush", Color.Parse("#00E5FF"));
            IBrush cyanCobaltBrush = ResolveBrush("BrandCyanCobaltVertical", Color.Parse("#0284C7"));
            IBrush cyanBrush = ResolveBrush("AccentPrimary", Color.Parse("#00E5FF"));
            IBrush iceHighlight = new SolidColorBrush(Color.Parse("#80F8FAFC"));

            DrawResourceGeometry(context, "BrandHeadbandGeometry", archBrush);
            DrawResourceGeometry(context, "BrandHeadbandHighlightGeometry", iceHighlight);
            DrawResourceGeometry(context, "BrandEarcupsOuterGeometry", cyanCobaltBrush);
            DrawResourceGeometry(context, "BrandUShapeGeometry", cyanCobaltBrush);
            DrawResourceGeometry(context, "BrandURibbonHighlightGeometry", cyanBrush);
            DrawResourceGeometry(context, "BrandWaveform5BarsGeometry", cyanBrush);
        }
    }

    private void RenderMonochrome(DrawingContext context, double size)
    {
        double scale = size / 24.0;
        IBrush brush = Foreground ?? ResolveBrush("TextPrimary", Color.Parse("#F8FAFC"));

        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            DrawResourceGeometry(context, "BrandMonochrome3BarGeometry", brush);
        }
    }

    private void DrawResourceGeometry(DrawingContext context, string key, IBrush brush)
    {
        if (TryFindLogoResource(key, out Geometry? geometry))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private IBrush ResolveBrush(string key, Color fallback)
    {
        if (TryFindLogoResource(key, out IBrush? brush))
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }

    private bool TryFindLogoResource<T>(string key, [NotNullWhen(true)] out T? resource)
        where T : class
    {
        if (this.TryFindResource(key, ActualThemeVariant, out object? obj) && obj is T typed)
        {
            resource = typed;
            return true;
        }

        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, ThemeVariant.Dark, out object? appObj) &&
            appObj is T appTyped)
        {
            resource = appTyped;
            return true;
        }

        resource = null;
        return false;
    }
}
