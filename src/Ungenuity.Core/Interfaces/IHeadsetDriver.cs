using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Models;

namespace Ungenuity.Core.Interfaces;

public interface IHeadsetDriver : IAsyncDisposable
{
    string DisplayName { get; }
    HeadsetCapabilities Capabilities { get; }
    HeadsetAudioTarget AudioTarget { get; }
    HeadsetConnectionState ConnectionState { get; }
    bool IsConnected { get; }
    ushort? VendorId => null;
    ushort? ProductId => null;
    string? FirmwareVersion => null;

    event EventHandler<bool>? ConnectionChanged;
    event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
