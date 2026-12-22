using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Core.Interfaces;

public interface IGlobalShortcutService
{
    bool IsSupported { get; }

    bool IsEnabled { get; }

    event EventHandler<ShortcutTriggeredEventArgs>? ShortcutTriggered;

    void UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings);

    Task<ShortcutTrigger?> CaptureNextTriggerAsync(CancellationToken cancellationToken = default);
}
