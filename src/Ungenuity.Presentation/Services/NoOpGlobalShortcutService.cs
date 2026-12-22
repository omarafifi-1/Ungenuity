using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Presentation.Services;

/// <summary>
/// Cross-platform no-op global shortcut service used when OS-level Raw Input is unavailable.
/// </summary>
public sealed class NoOpGlobalShortcutService : IGlobalShortcutService
{
    public bool IsSupported => false;

    public bool IsEnabled => false;

    public event EventHandler<ShortcutTriggeredEventArgs>? ShortcutTriggered
    {
        add { }
        remove { }
    }

    public void UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
    }

    public Task<ShortcutTrigger?> CaptureNextTriggerAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ShortcutTrigger?>(null);
}
