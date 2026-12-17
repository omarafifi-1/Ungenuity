namespace Ungenuity.App.Avalonia.Services;

public sealed record AvaloniaCommandLineOptions(bool ShowDesignGallery, bool EnableHidTrace)
{
    public static AvaloniaCommandLineOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return new AvaloniaCommandLineOptions(ShowDesignGallery: false, EnableHidTrace: false);
        }

        bool showGallery = args.Any(a => string.Equals(a, "--gallery", StringComparison.OrdinalIgnoreCase));
        bool hidTrace = args.Any(a => string.Equals(a, "--hid-trace", StringComparison.OrdinalIgnoreCase));
        return new AvaloniaCommandLineOptions(showGallery, hidTrace);
    }
}
