namespace Ungenuity.Core.Interfaces;

public interface IHardwareSurroundMonitor
{
    bool? IsHardwareSurroundEnabled { get; }

    event EventHandler<bool>? HardwareSurroundChanged;
}
