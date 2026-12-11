using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface ISpatialAudioService
{
    Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default);
    Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default);
}
