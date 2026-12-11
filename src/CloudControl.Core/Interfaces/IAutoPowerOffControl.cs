namespace CloudControl.Core.Interfaces;

public interface IAutoPowerOffControl
{
    Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default);
    Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default);
}
