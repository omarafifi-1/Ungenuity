using System.Runtime.InteropServices;
using CloudControl.Core.Interfaces;
using CloudControl.Core.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace CloudControl.Audio.Windows.Endpoints;

public sealed class WindowsAudioEndpointService : IAudioEndpointService
{
    private readonly Lock _syncRoot = new();
    private readonly string _headsetNameToken;
    private readonly MMDeviceEnumerator _enumerator;
    private readonly NotificationClient _notificationClient;

    private MMDevice? _trackedPlaybackDevice;
    private MMDevice? _trackedCaptureDevice;
    private AudioEndpointVolumeNotificationDelegate? _playbackVolumeHandler;
    private AudioEndpointVolumeNotificationDelegate? _captureVolumeHandler;
    private bool _disposed;

    public WindowsAudioEndpointService(string headsetNameToken = HeadsetEndpointMatcher.DefaultHeadsetNameToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headsetNameToken);
        _headsetNameToken = headsetNameToken.Trim();

        _enumerator = new MMDeviceEnumerator();
        _notificationClient = new NotificationClient(this);
        _enumerator.RegisterEndpointNotificationCallback(_notificationClient);

        RefreshTrackedDevices();
    }

    public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
    public event EventHandler? EndpointsChanged;

    public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EnumerateEndpoints(DataFlow.Render));
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EnumerateEndpoints(DataFlow.Capture));
    }

    public async Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default)
    {
        var endpoints = await GetPlaybackEndpointsAsync(cancellationToken).ConfigureAwait(false);
        return HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            _headsetNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
    }

    public async Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default)
    {
        var endpoints = await GetCaptureEndpointsAsync(cancellationToken).ConfigureAwait(false);
        return HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            _headsetNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);
    }

    public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        float volume = WithEndpointDevice(endpointId, static device => device.AudioEndpointVolume.MasterVolumeLevelScalar);
        return Task.FromResult(volume);
    }

    public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        float clamped = Math.Clamp(volumeScalar, 0.0f, 1.0f);
        WithEndpointDevice(endpointId, device =>
        {
            device.AudioEndpointVolume.MasterVolumeLevelScalar = clamped;
            return 0;
        });

        return Task.CompletedTask;
    }

    public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        bool muted = WithEndpointDevice(endpointId, static device => device.AudioEndpointVolume.Mute);
        return Task.FromResult(muted);
    }

    public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        WithEndpointDevice(endpointId, device =>
        {
            device.AudioEndpointVolume.Mute = muted;
            return 0;
        });

        return Task.CompletedTask;
    }

    public float GetPeakLevel(string endpointId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(endpointId))
        {
            return 0.0f;
        }

        try
        {
            float peak = WithEndpointDevice(endpointId, static device => device.AudioMeterInformation.MasterPeakValue);
            return Math.Clamp(peak, 0.0f, 1.0f);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return 0.0f;
        }
    }

    public float GetHeadsetMicPeakLevel()
    {
        lock (_syncRoot)
        {
            if (_disposed || _trackedCaptureDevice is null)
            {
                return 0.0f;
            }

            try
            {
                return Math.Clamp(_trackedCaptureDevice.AudioMeterInformation.MasterPeakValue, 0.0f, 1.0f);
            }
            catch (COMException)
            {
                return 0.0f;
            }
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DetachTrackedDevice(ref _trackedPlaybackDevice, ref _playbackVolumeHandler);
            DetachTrackedDevice(ref _trackedCaptureDevice, ref _captureVolumeHandler);

            try
            {
                _enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch (COMException)
            {
                // Ignore COM teardown errors during shutdown.
            }

            _enumerator.Dispose();
        }
    }

    private IReadOnlyList<AudioEndpointInfo> EnumerateEndpoints(DataFlow flow)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            string? defaultDeviceId = TryGetDefaultEndpointId(flow);
            var results = new List<AudioEndpointInfo>();

            var collection = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            foreach (MMDevice device in collection)
            {
                using (device)
                {
                    bool isDefault = defaultDeviceId is not null &&
                        string.Equals(device.ID, defaultDeviceId, StringComparison.OrdinalIgnoreCase);

                    results.Add(new AudioEndpointInfo(device.ID, device.FriendlyName, isDefault));
                }
            }

            return results;
        }
    }

    private T WithEndpointDevice<T>(string endpointId, Func<MMDevice, T> action)
    {
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_trackedPlaybackDevice is not null &&
                string.Equals(_trackedPlaybackDevice.ID, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                return action(_trackedPlaybackDevice);
            }

            if (_trackedCaptureDevice is not null &&
                string.Equals(_trackedCaptureDevice.ID, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                return action(_trackedCaptureDevice);
            }

            using MMDevice device = _enumerator.GetDevice(endpointId);
            return action(device);
        }
    }

    private void RefreshTrackedDevices()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            RebindTrackedDevice(
                DataFlow.Render,
                HeadsetEndpointMatcher.PlaybackConnectorToken,
                isCapture: false,
                ref _trackedPlaybackDevice,
                ref _playbackVolumeHandler);

            RebindTrackedDevice(
                DataFlow.Capture,
                HeadsetEndpointMatcher.CaptureConnectorToken,
                isCapture: true,
                ref _trackedCaptureDevice,
                ref _captureVolumeHandler);
        }
    }

    private void RebindTrackedDevice(
        DataFlow flow,
        string connectorToken,
        bool isCapture,
        ref MMDevice? currentDevice,
        ref AudioEndpointVolumeNotificationDelegate? currentHandler)
    {
        var endpoints = EnumerateEndpoints(flow);
        AudioEndpointInfo? match = HeadsetEndpointMatcher.FindBestMatch(endpoints, _headsetNameToken, connectorToken);

        if (match is null)
        {
            DetachTrackedDevice(ref currentDevice, ref currentHandler);
            return;
        }

        if (currentDevice is not null &&
            string.Equals(currentDevice.ID, match.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DetachTrackedDevice(ref currentDevice, ref currentHandler);

        try
        {
            MMDevice nextDevice = _enumerator.GetDevice(match.Id);
            string capturedId = nextDevice.ID;

            AudioEndpointVolumeNotificationDelegate handler = data =>
            {
                if (_disposed || data is null)
                {
                    return;
                }

                EndpointVolumeChanged?.Invoke(
                    this,
                    new AudioVolumeChangedEventArgs(
                        capturedId,
                        isCapture,
                        data.MasterVolume,
                        data.Muted));
            };

            nextDevice.AudioEndpointVolume.OnVolumeNotification += handler;
            currentDevice = nextDevice;
            currentHandler = handler;
        }
        catch (COMException)
        {
            DetachTrackedDevice(ref currentDevice, ref currentHandler);
        }
    }

    private static void DetachTrackedDevice(
        ref MMDevice? device,
        ref AudioEndpointVolumeNotificationDelegate? handler)
    {
        if (device is null)
        {
            handler = null;
            return;
        }

        try
        {
            if (handler is not null)
            {
                device.AudioEndpointVolume.OnVolumeNotification -= handler;
            }
        }
        catch (COMException)
        {
            // Device may already be unplugged.
        }
        finally
        {
            handler = null;
            device.Dispose();
            device = null;
        }
    }

    private string? TryGetDefaultEndpointId(DataFlow flow)
    {
        try
        {
            using MMDevice defaultDevice = _enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return defaultDevice.ID;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void ScheduleRefreshFromNotification()
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                RefreshTrackedDevices();
                if (!_disposed)
                {
                    EndpointsChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex) when (ex is COMException or ObjectDisposedException)
            {
                // Ignore transient COM races during rapid unplug/replug or shutdown.
            }
        });
    }

    private sealed class NotificationClient(WindowsAudioEndpointService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
            owner.ScheduleRefreshFromNotification();

        public void OnDeviceAdded(string pwstrDeviceId) =>
            owner.ScheduleRefreshFromNotification();

        public void OnDeviceRemoved(string deviceId) =>
            owner.ScheduleRefreshFromNotification();

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) =>
            owner.ScheduleRefreshFromNotification();

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            // Property updates do not change active endpoint topology.
        }
    }
}
