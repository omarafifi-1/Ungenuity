using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Cross-platform no-op audio endpoint service used when Windows Core Audio (WASAPI) is unavailable.
/// </summary>
public sealed class NoOpAudioEndpointService : IAudioEndpointService
{
    public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged
    {
        add { }
        remove { }
    }

    public event EventHandler? EndpointsChanged
    {
        add { }
        remove { }
    }

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);

    public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);

    public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<AudioEndpointInfo?>(null);

    public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<AudioEndpointInfo?>(null);

    public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) =>
        Task.FromResult(0.0f);

    public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<bool?> GetCaptureMuteAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<bool?>(null);

    public Task SetCaptureMuteAsync(bool muted, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public float GetPeakLevel(string endpointId) => 0.0f;

    public float GetHeadsetMicPeakLevel() => 0.0f;

    public void Dispose()
    {
    }
}
