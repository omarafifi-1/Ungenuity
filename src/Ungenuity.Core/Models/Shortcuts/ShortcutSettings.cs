namespace Ungenuity.Core.Models.Shortcuts;

public sealed record ShortcutSettings
{
    private readonly IReadOnlyList<ShortcutBinding> _bindings = [];

    public bool Enabled { get; init; }

    public bool AudioCuesEnabled { get; init; }

    public IReadOnlyList<ShortcutBinding> Bindings
    {
        get => _bindings;
        init => _bindings = value ?? [];
    }

    public static ShortcutSettings Default { get; } = new();
}
