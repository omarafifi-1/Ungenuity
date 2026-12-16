using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Ungenuity.App.Avalonia.ViewModels;
using Ungenuity.App.Avalonia.Views;
using AvaloniaApp = Ungenuity.App.Avalonia.App;

namespace Ungenuity.UiSnapshots;

internal static class Program
{
    private const int TargetWidth = 1280;
    private const int TargetHeight = 800;

    [STAThread]
    public static int Main(string[] args)
    {
        string repoRoot = FindRepoRoot();
        string outputDir = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
            ? Path.GetFullPath(args[0])
            : Path.Combine(repoRoot, "artifacts", "ui-snapshots");

        Directory.CreateDirectory(outputDir);

        AppBuilder.Configure<AvaloniaApp>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            })
            .SetupWithoutStarting();

        RenderSnapshot(Path.Combine(outputDir, "design-gallery.png"), scale: 1.0);
        RenderSnapshot(Path.Combine(outputDir, "design-gallery@1.5x.png"), scale: 1.5);

        return 0;
    }

    private static void RenderSnapshot(string outputPath, double scale)
    {
        var window = new Window
        {
            Width = TargetWidth,
            Height = TargetHeight,
            WindowDecorations = WindowDecorations.None,
            Background = null,
            Content = new DesignGalleryView
            {
                DataContext = new DesignGalleryViewModel(),
            },
        };

        window.Show();
        window.SetRenderScaling(scale);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        if (frame is null)
        {
            throw new InvalidOperationException($"Avalonia headless CaptureRenderedFrame() returned null for {outputPath}.");
        }

        frame.Save(outputPath, new PngBitmapEncoderOptions());

        Console.WriteLine($"Saved {outputPath} ({frame.PixelSize.Width}x{frame.PixelSize.Height}, scale {scale:0.##}x)");
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Ungenuity.sln")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Directory.GetCurrentDirectory();
    }
}
