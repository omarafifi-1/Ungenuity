using System.Numerics;

namespace Ungenuity.Core.Models.Shortcuts;

public sealed record ShortcutValidationResult(bool IsValid, string? ErrorMessage = null)
{
    public static ShortcutValidationResult Valid { get; } = new(IsValid: true);

    public static ShortcutValidationResult Failure(string errorMessage) =>
        new(IsValid: false, ErrorMessage: errorMessage);
}

public sealed record ShortcutTrigger(
    ShortcutInputKind InputKind,
    ShortcutKey Key,
    ShortcutModifiers Modifiers = ShortcutModifiers.None)
{
    public const int MaxModifiers = 2;

    private const ShortcutModifiers AllValidModifiers =
        ShortcutModifiers.Ctrl |
        ShortcutModifiers.Alt |
        ShortcutModifiers.Shift |
        ShortcutModifiers.Win;

    public bool IsValid => Validate().IsValid;

    public bool IsBareTypingKey =>
        Modifiers == ShortcutModifiers.None &&
        InputKind == ShortcutInputKind.Keyboard &&
        IsTypingKey(Key);

    public static bool IsMouseKey(ShortcutKey key) =>
        key is ShortcutKey.MouseMiddle or ShortcutKey.MouseX1 or ShortcutKey.MouseX2;

    public ShortcutValidationResult Validate()
    {
        if (!Enum.IsDefined(InputKind))
        {
            return ShortcutValidationResult.Failure($"Unsupported shortcut input kind '{InputKind}'.");
        }

        if (!Enum.IsDefined(Key))
        {
            return ShortcutValidationResult.Failure($"Unsupported shortcut key '{Key}'.");
        }

        if ((Modifiers & ~AllValidModifiers) != 0)
        {
            return ShortcutValidationResult.Failure($"Unsupported shortcut modifiers '{Modifiers}'.");
        }

        int modifierCount = BitOperations.PopCount((uint)Modifiers);
        if (modifierCount > MaxModifiers)
        {
            return ShortcutValidationResult.Failure(
                $"Shortcut triggers support at most {MaxModifiers} modifiers (found {modifierCount}).");
        }

        bool isMouseKey = IsMouseKey(Key);
        if (InputKind == ShortcutInputKind.MouseButton && !isMouseKey)
        {
            return ShortcutValidationResult.Failure(
                $"Key '{Key}' cannot be used with {nameof(ShortcutInputKind.MouseButton)}.");
        }

        if (InputKind == ShortcutInputKind.Keyboard && isMouseKey)
        {
            return ShortcutValidationResult.Failure(
                $"Mouse button '{Key}' cannot be used with {nameof(ShortcutInputKind.Keyboard)}.");
        }

        return ShortcutValidationResult.Valid;
    }

    public string ToDisplayString()
    {
        var parts = new List<string>(capacity: 3);

        if (Modifiers.HasFlag(ShortcutModifiers.Ctrl))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(ShortcutModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(ShortcutModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(ShortcutModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(FormatKeyName(Key));
        return string.Join(" + ", parts);
    }

    private static bool IsTypingKey(ShortcutKey key) => key switch
    {
        >= ShortcutKey.A and <= ShortcutKey.Z => true,
        >= ShortcutKey.D0 and <= ShortcutKey.D9 => true,
        ShortcutKey.Space or ShortcutKey.Enter or ShortcutKey.Tab or ShortcutKey.Backspace => true,
        ShortcutKey.OemTilde or
        ShortcutKey.OemMinus or
        ShortcutKey.OemPlus or
        ShortcutKey.OemOpenBrackets or
        ShortcutKey.OemCloseBrackets or
        ShortcutKey.OemSemicolon or
        ShortcutKey.OemQuotes or
        ShortcutKey.OemComma or
        ShortcutKey.OemPeriod or
        ShortcutKey.OemQuestion or
        ShortcutKey.OemPipe => true,
        _ => false,
    };

    private static string FormatKeyName(ShortcutKey key) => key switch
    {
        ShortcutKey.MouseMiddle => "Middle Click",
        ShortcutKey.MouseX1 => "Mouse4",
        ShortcutKey.MouseX2 => "Mouse5",
        ShortcutKey.D0 => "0",
        ShortcutKey.D1 => "1",
        ShortcutKey.D2 => "2",
        ShortcutKey.D3 => "3",
        ShortcutKey.D4 => "4",
        ShortcutKey.D5 => "5",
        ShortcutKey.D6 => "6",
        ShortcutKey.D7 => "7",
        ShortcutKey.D8 => "8",
        ShortcutKey.D9 => "9",
        ShortcutKey.NumPad0 => "NumPad 0",
        ShortcutKey.NumPad1 => "NumPad 1",
        ShortcutKey.NumPad2 => "NumPad 2",
        ShortcutKey.NumPad3 => "NumPad 3",
        ShortcutKey.NumPad4 => "NumPad 4",
        ShortcutKey.NumPad5 => "NumPad 5",
        ShortcutKey.NumPad6 => "NumPad 6",
        ShortcutKey.NumPad7 => "NumPad 7",
        ShortcutKey.NumPad8 => "NumPad 8",
        ShortcutKey.NumPad9 => "NumPad 9",
        ShortcutKey.NumPadMultiply => "NumPad *",
        ShortcutKey.NumPadAdd => "NumPad +",
        ShortcutKey.NumPadSubtract => "NumPad -",
        ShortcutKey.NumPadDecimal => "NumPad .",
        ShortcutKey.NumPadDivide => "NumPad /",
        ShortcutKey.PageUp => "Page Up",
        ShortcutKey.PageDown => "Page Down",
        ShortcutKey.ScrollLock => "Scroll Lock",
        ShortcutKey.PrintScreen => "Print Screen",
        ShortcutKey.OemTilde => "`",
        ShortcutKey.OemMinus => "-",
        ShortcutKey.OemPlus => "=",
        ShortcutKey.OemOpenBrackets => "[",
        ShortcutKey.OemCloseBrackets => "]",
        ShortcutKey.OemSemicolon => ";",
        ShortcutKey.OemQuotes => "'",
        ShortcutKey.OemComma => ",",
        ShortcutKey.OemPeriod => ".",
        ShortcutKey.OemQuestion => "/",
        ShortcutKey.OemPipe => "\\",
        _ => key.ToString(),
    };
}
