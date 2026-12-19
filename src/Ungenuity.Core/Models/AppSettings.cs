namespace Ungenuity.Core.Models;

public sealed record AppSettings(
    bool StartMinimizedToTray = true,
    bool CheckForUpdatesAutomatically = true,
    string? SkippedUpdateVersion = null)
{
    public static AppSettings Default { get; } = new();
}
