namespace Ungenuity.Core.Interfaces;

public interface IHardwareSidetoneMonitor
{
    bool? IsHardwareSidetoneEnabled { get; }

    event EventHandler<bool>? HardwareSidetoneChanged;
}
