namespace CloudControl.Core.Interfaces;

public interface IBatteryMonitor
{
    Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default);
    Task<bool> IsChargingAsync(CancellationToken cancellationToken = default);

    event EventHandler<int>? BatteryLevelChanged;
}
