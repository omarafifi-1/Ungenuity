namespace Ungenuity.Core.Interfaces;

public interface IBoomMicMonitor
{
    bool? IsBoomMicAttached { get; }

    event EventHandler<bool>? BoomMicAttachedChanged;
}
