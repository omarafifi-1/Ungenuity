using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface IDspConfigWriter
{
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
