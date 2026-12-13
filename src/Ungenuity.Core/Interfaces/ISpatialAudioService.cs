using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface ISpatialAudioService
{
    void SetAudioTarget(HeadsetAudioTarget audioTarget);

    void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint);

    Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default);
    Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default);
}
