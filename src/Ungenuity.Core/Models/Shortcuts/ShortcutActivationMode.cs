namespace Ungenuity.Core.Models.Shortcuts;

public enum ShortcutActivationMode
{
    Toggle = 0,
    Hold = 1,
}

public static class ShortcutActionExtensions
{
    public static IReadOnlyList<ShortcutAction> AllActions { get; } =
    [
        ShortcutAction.ToggleMicMute,
        ShortcutAction.PushToMuteMic,
        ShortcutAction.ToggleSidetone,
        ShortcutAction.ToggleEqBypass,
        ShortcutAction.ToggleRnNoise,
        ShortcutAction.ToggleSpatialAudio,
    ];

    public static ShortcutActivationMode GetActivationMode(this ShortcutAction action) =>
        action == ShortcutAction.PushToMuteMic
            ? ShortcutActivationMode.Hold
            : ShortcutActivationMode.Toggle;
}
