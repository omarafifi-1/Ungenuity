using CloudControl.Core.Capabilities;

namespace CloudControl.Core.Interfaces;

public interface IHeadsetDriver : IAsyncDisposable
{
    string DisplayName { get; }
    HeadsetCapabilities Capabilities { get; }
    bool IsConnected { get; }

    event EventHandler<bool>? ConnectionChanged;

    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
