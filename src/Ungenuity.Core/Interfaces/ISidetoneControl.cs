using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface ISidetoneControl
{
    SidetoneGainRange SidetoneGainRange => SidetoneGainRange.Cloud3WiredDefault;

    event EventHandler<bool>? SidetoneEnabledChanged
    {
        add { }
        remove { }
    }

    Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default);
    Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default);
    Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default);
}
