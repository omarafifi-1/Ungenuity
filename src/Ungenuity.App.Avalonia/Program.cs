using Avalonia;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AvaloniaCommandLineOptions options = AvaloniaCommandLineOptions.Parse(args);

        SingleInstanceCoordinator? singleInstance = null;
        if (!options.ShowDesignGallery)
        {
            singleInstance = SingleInstanceCoordinator.Acquire();
            if (!singleInstance.IsPrimaryInstance)
            {
                singleInstance.TrySignalPrimary();
                singleInstance.Dispose();
                return 0;
            }

            App.SetSingleInstanceCoordinator(singleInstance);
        }

        try
        {
            UiScaleResolver.ApplyFromSettings();
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            App.ReleaseSingleInstanceCoordinator();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software],
            })
            .With(new X11PlatformOptions
            {
                RenderingMode = [X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software],
                UseDBusMenu = true,
                WmClass = AppIdentity.LinuxApplicationId,
            })
            .LogToTrace();
}
