using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IBatteryMonitor
{
    Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default);
    Task<bool> IsChargingAsync(CancellationToken cancellationToken = default);

    event EventHandler<int>? BatteryLevelChanged;
    event EventHandler<BatteryStatus>? BatteryStatusChanged;
}
