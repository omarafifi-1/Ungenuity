using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface IAudioEndpointService
{
    Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default);
    Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default);
    Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default);
    Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default);
    Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default);
}
