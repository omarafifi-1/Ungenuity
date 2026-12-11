using CloudControl.Core.Models;

namespace CloudControl.Core.Interfaces;

public interface IProfileStore
{
    Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default);
    Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default);
    Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(string profileId, CancellationToken cancellationToken = default);
    Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default);
    Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default);
}
