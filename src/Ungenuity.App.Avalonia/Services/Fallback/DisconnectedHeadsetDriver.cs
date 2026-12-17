using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;

namespace Ungenuity.App.Avalonia.Services.Fallback;

/// <summary>
/// Safe disconnected headset driver used when running on non-Windows hosts or when no supported headset is attached.
/// </summary>
public sealed class DisconnectedHeadsetDriver : IHeadsetDriver
{
    public string DisplayName => "No Headset";

    public HeadsetCapabilities Capabilities => HeadsetCapabilities.None;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;

    public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Disconnected;

    public bool IsConnected => false;

    public event EventHandler<bool>? ConnectionChanged
    {
        add { }
        remove { }
    }

    public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged
    {
        add { }
        remove { }
    }

    public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
