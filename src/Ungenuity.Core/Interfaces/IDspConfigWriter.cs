using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IDspConfigWriter
{
    void SetAudioTarget(HeadsetAudioTarget audioTarget);

    void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint);

    void EnsureMasterConfigIncludes();

    Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default);

    Task ApplyPlaybackAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null,
        CancellationToken cancellationToken = default);

    Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default);

    Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default);
}
