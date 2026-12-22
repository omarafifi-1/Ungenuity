namespace Ungenuity.Core.Models.Shortcuts;

public sealed class ShortcutTriggeredEventArgs(ShortcutAction action, bool isPressed) : EventArgs
{
    public ShortcutAction Action { get; } = action;

    public bool IsPressed { get; } = isPressed;
}
