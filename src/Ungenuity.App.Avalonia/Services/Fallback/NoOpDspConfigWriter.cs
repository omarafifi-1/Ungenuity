using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Cross-platform no-op DSP config writer used when Equalizer APO is unavailable.
/// </summary>
public sealed class NoOpDspConfigWriter : IDspConfigWriter
{
    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);
    }

    public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
    {
    }

    public void EnsureMasterConfigIncludes()
    {
    }

    public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ApplyPlaybackAsync(
        EqProfile eqProfile,
        SpatialMode spatialMode = SpatialMode.Off,
        string? heSuViWavPath = null,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
