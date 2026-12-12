namespace Ungenuity.Core.Interfaces;

public interface IHardwareMicMuteMonitor
{
    bool? IsHardwareMicMuted { get; }

    event EventHandler<bool>? HardwareMicMuteChanged;
}
