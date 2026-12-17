using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Ungenuity.App.Avalonia.Controls;

namespace Ungenuity.App.Avalonia.Services;

/// <summary>
/// Renders vectorized Ungenuity brand marks into <see cref="WindowIcon"/> instances
/// for the native system tray (3-bar monochrome) and application window/taskbar (full-color tile).
/// </summary>
public static class AvaloniaTrayIconFactory
{
    public static WindowIcon? CreateTrayIcon(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return RenderControlToWindowIcon(
            new UngenuityLogo
            {
                Width = 32,
                Height = 32,
                Variant = UngenuityLogoVariant.MonochromeTray,
                Foreground = ResolveBrush(app, "TextPrimary", Color.Parse("#F8FAFC")),
            },
            sizePx: 32);
    }

    public static WindowIcon? CreateAppWindowIcon(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return RenderControlToWindowIcon(
            new UngenuityLogo
            {
                Width = 64,
                Height = 64,
                Variant = UngenuityLogoVariant.AppIcon,
            },
            sizePx: 64);
    }

    private static WindowIcon? RenderControlToWindowIcon(Control control, int sizePx)
    {
        try
        {
            control.Measure(new Size(sizePx, sizePx));
            control.Arrange(new Rect(0, 0, sizePx, sizePx));

            using var bitmap = new RenderTargetBitmap(new PixelSize(sizePx, sizePx), new Vector(96, 96));
            bitmap.Render(control);

            using var ms = new MemoryStream();
            bitmap.Save(ms, new PngBitmapEncoderOptions());
            ms.Position = 0;
            return new WindowIcon(ms);
        }
        catch
        {
            return null;
        }
    }

    private static IBrush ResolveBrush(Application app, string key, Color fallback)
    {
        if (app.TryGetResource(key, ThemeVariant.Dark, out object? obj) && obj is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }
}
