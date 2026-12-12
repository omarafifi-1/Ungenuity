using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IHardwareEqControl
{
    Task<bool?> GetHardwareEqEnabledAsync(CancellationToken cancellationToken = default);
    Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default);
}
