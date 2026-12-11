namespace CloudControl.Core.Interfaces;

public interface ISidetoneControl
{
    Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default);
    Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default);
    Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default);
}
