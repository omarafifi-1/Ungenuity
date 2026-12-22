namespace Ungenuity.Core.Models.Shortcuts;

public sealed record ShortcutBinding(
    ShortcutAction Action,
    ShortcutTrigger? Trigger = null,
    bool IsEnabled = true);
