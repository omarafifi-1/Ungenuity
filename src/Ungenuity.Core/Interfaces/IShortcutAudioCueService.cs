using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Core.Interfaces;

public interface IShortcutAudioCueService
{
    void PlayCue(ShortcutCueKind cue);
}

public sealed class NoOpShortcutAudioCueService : IShortcutAudioCueService
{
    private NoOpShortcutAudioCueService()
    {
    }

    public static NoOpShortcutAudioCueService Instance { get; } = new();

    public void PlayCue(ShortcutCueKind cue)
    {
    }
}
