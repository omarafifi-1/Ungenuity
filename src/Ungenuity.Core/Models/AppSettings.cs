using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Core.Models;

public sealed record AppSettings(
    bool StartMinimizedToTray = true,
    bool CheckForUpdatesAutomatically = true,
    string? SkippedUpdateVersion = null)
{
    private readonly ShortcutSettings _shortcuts = ShortcutSettings.Default;
    private readonly string _uiScale = UiScaleSetting.Auto;

    public ShortcutSettings Shortcuts
    {
        get => _shortcuts;
        init => _shortcuts = value ?? ShortcutSettings.Default;
    }

    public string UiScale
    {
        get => _uiScale;
        init => _uiScale = UiScaleSetting.Normalize(value);
    }

    public static AppSettings Default { get; } = new();
}
