namespace Ungenuity.Core.Interfaces;

public interface IVoicePromptControl
{
    Task<bool> GetVoicePromptsEnabledAsync(CancellationToken cancellationToken = default);
    Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
}
