namespace Ungenuity.App.Avalonia.Services;

public sealed record AvaloniaCommandLineOptions(
    bool ShowDesignGallery,
    bool EnableHidTrace,
    bool StartMinimized = false)
{
    public const string GalleryArgument = "--gallery";
    public const string HidTraceArgument = "--hid-trace";
    public const string MinimizedArgument = "--minimized";

    public static AvaloniaCommandLineOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return new AvaloniaCommandLineOptions(ShowDesignGallery: false, EnableHidTrace: false, StartMinimized: false);
        }

        bool showGallery = args.Any(a => string.Equals(a, GalleryArgument, StringComparison.OrdinalIgnoreCase));
        bool hidTrace = args.Any(a => string.Equals(a, HidTraceArgument, StringComparison.OrdinalIgnoreCase));
        bool startMinimized = args.Any(a => string.Equals(a, MinimizedArgument, StringComparison.OrdinalIgnoreCase));
        return new AvaloniaCommandLineOptions(showGallery, hidTrace, startMinimized);
    }
}
