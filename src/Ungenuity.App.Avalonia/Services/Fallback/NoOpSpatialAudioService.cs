using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Cross-platform no-op spatial audio service used when Windows Spatial Sound / SoundVolumeView is unavailable.
/// </summary>
public sealed class NoOpSpatialAudioService : ISpatialAudioService
{
    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
    }

    public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint)
    {
    }

    public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(SpatialMode.Off);

    public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
    {
        SpatialSwitchResult result = mode == SpatialMode.Off
            ? new SpatialSwitchResult(Succeeded: true, RequestedMode: SpatialMode.Off)
            : new SpatialSwitchResult(
                Succeeded: false,
                RequestedMode: mode,
                ErrorMessage: "Windows Spatial Sound is not available on this platform.");

        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off]);
}
