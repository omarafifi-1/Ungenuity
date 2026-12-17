using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IAudioEndpointService : IDisposable
{
    event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
    event EventHandler? EndpointsChanged;

    void SetAudioTarget(HeadsetAudioTarget audioTarget);

    Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default);
    Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default);
    Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default);
    Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default);
    Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default);
    Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default);
    Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default);
    float GetPeakLevel(string endpointId);
    float GetHeadsetMicPeakLevel();

    void StartMicMetering()
    {
    }

    void StopMicMetering()
    {
    }
}
