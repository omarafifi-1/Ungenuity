using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface IDspConfigWriter
{
    Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default);
    Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default);
    Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default);
}
