using System.Runtime.InteropServices;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Ungenuity.Audio.Windows.Endpoints;

public sealed class WindowsAudioEndpointService : IAudioEndpointService
{
    private static readonly TimeSpan PeakPollTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly PropertyKey PkeyDeviceInterfaceFriendlyName =
        new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);

    private readonly MtaComDispatcher _mtaDispatcher = new();
    private string _headsetNameToken;
    private string _playbackConnectorToken = HeadsetEndpointMatcher.PlaybackConnectorToken;

    private MMDeviceEnumerator? _enumerator;
    private NotificationClient? _notificationClient;
    private MMDevice? _trackedPlaybackDevice;
    private MMDevice? _trackedCaptureDevice;
    private AudioEndpointVolumeNotificationDelegate? _playbackVolumeHandler;
    private AudioEndpointVolumeNotificationDelegate? _captureVolumeHandler;
    private WasapiCapture? _activeMicCapture;
    private MMDevice? _activeMicCaptureDevice;
    private string? _activeMicCaptureEndpointId;
    private volatile bool _micMeteringRequested;
    private volatile bool _captureRunning;
    private volatile bool _captureFallbackToMeterInfo;
    private int _captureLiveLevelBits;
    private long _lastCaptureFrameTicks;
    private volatile bool _initialized;
    private int _disposedFlag;

    public WindowsAudioEndpointService(string headsetNameToken = HeadsetEndpointMatcher.DefaultHeadsetNameToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headsetNameToken);
        _headsetNameToken = headsetNameToken.Trim();
    }

    public string HeadsetNameToken => Volatile.Read(ref _headsetNameToken);

    internal string PlaybackConnectorToken => Volatile.Read(ref _playbackConnectorToken);

    private bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
    public event EventHandler? EndpointsChanged;

    public void SetAudioTarget(HeadsetAudioTarget audioTarget)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(audioTarget);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioTarget.EndpointNameToken);

        Volatile.Write(ref _headsetNameToken, audioTarget.EndpointNameToken.Trim());
        Volatile.Write(ref _playbackConnectorToken, HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(audioTarget));

        if (_initialized && !IsDisposed)
        {
            ScheduleRefreshFromNotification();
        }
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeAudioBackendAsync(
            () => EnumerateEndpointsOnMta(DataFlow.Render),
            "enumerating playback endpoints",
            cancellationToken);
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return InvokeAudioBackendAsync(
            () => EnumerateEndpointsOnMta(DataFlow.Capture),
            "enumerating capture endpoints",
            cancellationToken);
    }

    public async Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default)
    {
        var endpoints = await GetPlaybackEndpointsAsync(cancellationToken).ConfigureAwait(false);
        return HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            Volatile.Read(ref _headsetNameToken),
            Volatile.Read(ref _playbackConnectorToken));
    }

    public async Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default)
    {
        var endpoints = await GetCaptureEndpointsAsync(cancellationToken).ConfigureAwait(false);
        return HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            Volatile.Read(ref _headsetNameToken),
            HeadsetEndpointMatcher.CaptureConnectorToken);
    }

    public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        return InvokeAudioBackendAsync(
            () => WithEndpointDeviceOnMta(endpointId, static device => device.AudioEndpointVolume.MasterVolumeLevelScalar),
            "reading master volume",
            cancellationToken);
    }

    public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        float clamped = Math.Clamp(volumeScalar, 0.0f, 1.0f);
        return InvokeAudioBackendAsync(
            () => WithEndpointDeviceOnMta(endpointId, device =>
            {
                device.AudioEndpointVolume.MasterVolumeLevelScalar = clamped;
                return 0;
            }),
            "setting master volume",
            cancellationToken);
    }

    public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        return InvokeAudioBackendAsync(
            () => WithEndpointDeviceOnMta(endpointId, static device => device.AudioEndpointVolume.Mute),
            "reading mute state",
            cancellationToken);
    }

    public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        cancellationToken.ThrowIfCancellationRequested();

        return InvokeAudioBackendAsync(
            () => WithEndpointDeviceOnMta(endpointId, device =>
            {
                device.AudioEndpointVolume.Mute = muted;
                return 0;
            }),
            "setting mute state",
            cancellationToken);
    }

    public Task<bool?> GetCaptureMuteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        return InvokeAudioBackendAsync(GetCaptureMuteOnMta, "reading capture mute state", cancellationToken);
    }

    public Task SetCaptureMuteAsync(bool muted, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        return InvokeAudioBackendAsync(() =>
        {
            SetCaptureMuteOnMta(muted);
            return 0;
        }, "setting capture mute state", cancellationToken);
    }

    private Task<T> InvokeAudioBackendAsync<T>(
        Func<T> action,
        string operationName,
        CancellationToken cancellationToken) =>
        _mtaDispatcher.InvokeAsync(() =>
        {
            try
            {
                return action();
            }
            catch (COMException ex)
            {
                throw new AudioBackendException(
                    $"Windows Core Audio error during {operationName} (HRESULT 0x{ex.HResult:X8}): {ex.Message}",
                    ex,
                    ex.HResult);
            }
        }, cancellationToken);

    public float GetPeakLevel(string endpointId)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(endpointId))
        {
            return 0.0f;
        }

        try
        {
            if (_mtaDispatcher.TryInvokeSynchronous(
                    () => WithEndpointDeviceOnMta(endpointId, static device => device.AudioMeterInformation.MasterPeakValue),
                    PeakPollTimeout,
                    out float peak))
            {
                return Math.Clamp(peak, 0.0f, 1.0f);
            }

            return 0.0f;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            return 0.0f;
        }
    }

    public void StartMicMetering()
    {
        if (IsDisposed)
        {
            return;
        }

        _micMeteringRequested = true;
        _mtaDispatcher.EnqueueFireAndForget(EnsureMicCaptureMatchesStateOnMta);
    }

    public void StopMicMetering()
    {
        _micMeteringRequested = false;
        _captureRunning = false;
        _captureFallbackToMeterInfo = false;
        Volatile.Write(ref _captureLiveLevelBits, 0);

        if (IsDisposed)
        {
            return;
        }

        _mtaDispatcher.EnqueueFireAndForget(StopMicCaptureOnMta);
    }

    public float GetHeadsetMicPeakLevel()
    {
        if (IsDisposed || !_initialized)
        {
            return 0.0f;
        }

        if (_captureRunning)
        {
            float level = BitConverter.Int32BitsToSingle(Volatile.Read(ref _captureLiveLevelBits));
            long ageMs = Environment.TickCount64 - Volatile.Read(ref _lastCaptureFrameTicks);
            if (ageMs > 120 && level > 0.0f)
            {
                level = AudioSampleLevelCalculator.SmoothLevel(level, 0.0f);
                Volatile.Write(ref _captureLiveLevelBits, BitConverter.SingleToInt32Bits(level));
            }

            return Math.Clamp(level, 0.0f, 1.0f);
        }

        try
        {
            if (_mtaDispatcher.TryInvokeSynchronous(
                    ReadHeadsetMicPeakLevelOnMta,
                    PeakPollTimeout,
                    out float peak))
            {
                return peak;
            }

            return 0.0f;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            return 0.0f;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
        {
            return;
        }

        _mtaDispatcher.DisposeWithCleanup(DisposeComResourcesOnMta);
    }

    private bool? GetCaptureMuteOnMta()
    {
        EnsureInitializedOnMta();
        if (_trackedCaptureDevice is null)
        {
            RefreshTrackedDevicesOnMta();
        }

        if (_trackedCaptureDevice is null)
        {
            return null;
        }

        try
        {
            return _trackedCaptureDevice.AudioEndpointVolume.Mute;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            StopMicCaptureOnMta();
            DetachTrackedDevice(ref _trackedCaptureDevice, ref _captureVolumeHandler);
            ScheduleRefreshFromNotification();
            return null;
        }
    }

    private void SetCaptureMuteOnMta(bool muted)
    {
        EnsureInitializedOnMta();
        if (_trackedCaptureDevice is null)
        {
            RefreshTrackedDevicesOnMta();
        }

        if (_trackedCaptureDevice is null)
        {
            return;
        }

        try
        {
            _trackedCaptureDevice.AudioEndpointVolume.Mute = muted;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            StopMicCaptureOnMta();
            DetachTrackedDevice(ref _trackedCaptureDevice, ref _captureVolumeHandler);
            ScheduleRefreshFromNotification();
        }
    }

    private float ReadHeadsetMicPeakLevelOnMta()
    {
        if (IsDisposed || !_initialized || _trackedCaptureDevice is null)
        {
            return 0.0f;
        }

        try
        {
            float raw = Math.Clamp(_trackedCaptureDevice.AudioMeterInformation.MasterPeakValue, 0.0f, 1.0f);
            return _micMeteringRequested && _captureFallbackToMeterInfo
                ? AudioSampleLevelCalculator.LinearToMeterScalar(raw)
                : raw;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or ObjectDisposedException)
        {
            // Device handle may have been invalidated by USB unplug or audio service restart.
            StopMicCaptureOnMta();
            DetachTrackedDevice(ref _trackedCaptureDevice, ref _captureVolumeHandler);
            ScheduleRefreshFromNotification();
            return 0.0f;
        }
    }

    private MMDeviceEnumerator EnsureInitializedOnMta()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_enumerator is not null)
        {
            return _enumerator;
        }

        _enumerator = new MMDeviceEnumerator();
        _notificationClient = new NotificationClient(this);
        _enumerator.RegisterEndpointNotificationCallback(_notificationClient);
        _initialized = true;
        RefreshTrackedDevicesOnMta();
        return _enumerator;
    }

    private IReadOnlyList<AudioEndpointInfo> EnumerateEndpointsOnMta(DataFlow flow)
    {
        MMDeviceEnumerator enumerator = EnsureInitializedOnMta();

        string? defaultDeviceId = TryGetDefaultEndpointIdOnMta(enumerator, flow);
        var results = new List<AudioEndpointInfo>();

        var collection = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
        foreach (MMDevice device in collection)
        {
            using (device)
            {
                string id = device.ID;
                bool isDefault = defaultDeviceId is not null &&
                    string.Equals(id, defaultDeviceId, StringComparison.OrdinalIgnoreCase);

                string? interfaceFriendlyName = TryReadDeviceInterfaceFriendlyName(device);
                results.Add(new AudioEndpointInfo(
                    id,
                    device.FriendlyName,
                    isDefault,
                    DeviceInterfaceFriendlyName: interfaceFriendlyName,
                    EndpointGuid: AudioEndpointInfo.ExtractEndpointGuid(id)));
            }
        }

        return results;
    }

    private static string? TryReadDeviceInterfaceFriendlyName(MMDevice device)
    {
        try
        {
            PropertyStore? properties = device.Properties;
            if (properties is null || !properties.Contains(PkeyDeviceInterfaceFriendlyName))
            {
                return null;
            }

            string? raw = properties[PkeyDeviceInterfaceFriendlyName].Value as string;
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private T WithEndpointDeviceOnMta<T>(string endpointId, Func<MMDevice, T> action)
    {
        MMDeviceEnumerator enumerator = EnsureInitializedOnMta();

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

        using MMDevice device = enumerator.GetDevice(endpointId);
        return action(device);
    }

    private void RefreshTrackedDevicesOnMta()
    {
        if (IsDisposed || !_initialized)
        {
            return;
        }

        RebindTrackedDeviceOnMta(
            DataFlow.Render,
            Volatile.Read(ref _playbackConnectorToken),
            isCapture: false,
            ref _trackedPlaybackDevice,
            ref _playbackVolumeHandler);

        RebindTrackedDeviceOnMta(
            DataFlow.Capture,
            HeadsetEndpointMatcher.CaptureConnectorToken,
            isCapture: true,
            ref _trackedCaptureDevice,
            ref _captureVolumeHandler);

        EnsureMicCaptureMatchesStateOnMta();
    }

    private void RebindTrackedDeviceOnMta(
        DataFlow flow,
        string connectorToken,
        bool isCapture,
        ref MMDevice? currentDevice,
        ref AudioEndpointVolumeNotificationDelegate? currentHandler)
    {
        MMDeviceEnumerator enumerator = EnsureInitializedOnMta();
        IReadOnlyList<AudioEndpointInfo> endpoints = EnumerateEndpointsOnMta(flow);
        AudioEndpointInfo? match = HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            Volatile.Read(ref _headsetNameToken),
            connectorToken);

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
            MMDevice nextDevice = enumerator.GetDevice(match.Id);
            string capturedId = nextDevice.ID;

            AudioEndpointVolumeNotificationDelegate handler = data =>
            {
                if (IsDisposed || data is null)
                {
                    return;
                }

                try
                {
                    EndpointVolumeChanged?.Invoke(
                        this,
                        new AudioVolumeChangedEventArgs(
                            capturedId,
                            isCapture,
                            data.MasterVolume,
                            data.Muted));
                }
                catch
                {
                    // Never allow managed exceptions to unwind across native COM notification callbacks.
                }
            };

            nextDevice.AudioEndpointVolume.OnVolumeNotification += handler;
            currentDevice = nextDevice;
            currentHandler = handler;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            DetachTrackedDevice(ref currentDevice, ref currentHandler);
        }
    }

    private void DisposeComResourcesOnMta()
    {
        StopMicCaptureOnMta();
        DetachTrackedDevice(ref _trackedPlaybackDevice, ref _playbackVolumeHandler);
        DetachTrackedDevice(ref _trackedCaptureDevice, ref _captureVolumeHandler);

        if (_enumerator is not null)
        {
            if (_notificationClient is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_notificationClient);
                }
                catch (COMException)
                {
                    // Ignore COM teardown errors during shutdown.
                }
            }

            _enumerator.Dispose();
            _enumerator = null;
            _notificationClient = null;
        }
    }

    private void EnsureMicCaptureMatchesStateOnMta()
    {
        if (IsDisposed || !_micMeteringRequested)
        {
            StopMicCaptureOnMta();
            return;
        }

        MMDeviceEnumerator enumerator = EnsureInitializedOnMta();
        if (_trackedCaptureDevice is null)
        {
            StopMicCaptureOnMta();
            return;
        }

        string targetId = _trackedCaptureDevice.ID;
        if (_activeMicCapture is not null &&
            _captureRunning &&
            string.Equals(_activeMicCaptureEndpointId, targetId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        StopMicCaptureOnMta();

        MMDevice? captureDevice = null;
        WasapiCapture? capture = null;
        try
        {
            captureDevice = enumerator.GetDevice(targetId);
            capture = new WasapiCapture(captureDevice, useEventSync: true, audioBufferMillisecondsLength: 30);
            capture.DataAvailable += OnMicCaptureDataAvailable;
            capture.RecordingStopped += OnMicCaptureRecordingStopped;

            _activeMicCaptureDevice = captureDevice;
            _activeMicCapture = capture;
            _activeMicCaptureEndpointId = targetId;
            _captureFallbackToMeterInfo = false;
            _captureRunning = true;
            Volatile.Write(ref _captureLiveLevelBits, 0);
            Volatile.Write(ref _lastCaptureFrameTicks, Environment.TickCount64);

            capture.StartRecording();
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (capture is not null)
            {
                capture.DataAvailable -= OnMicCaptureDataAvailable;
                capture.RecordingStopped -= OnMicCaptureRecordingStopped;
                capture.Dispose();
            }
            else
            {
                captureDevice?.Dispose();
            }

            _activeMicCapture = null;
            _activeMicCaptureDevice = null;
            _activeMicCaptureEndpointId = null;
            _captureRunning = false;
            _captureFallbackToMeterInfo = true;
            Volatile.Write(ref _captureLiveLevelBits, 0);
        }
    }

    private void StopMicCaptureOnMta()
    {
        WasapiCapture? capture = _activeMicCapture;
        MMDevice? captureDevice = _activeMicCaptureDevice;

        _activeMicCapture = null;
        _activeMicCaptureDevice = null;
        _activeMicCaptureEndpointId = null;
        _captureRunning = false;
        Volatile.Write(ref _captureLiveLevelBits, 0);

        if (capture is not null)
        {
            capture.DataAvailable -= OnMicCaptureDataAvailable;
            capture.RecordingStopped -= OnMicCaptureRecordingStopped;
            try
            {
                capture.StopRecording();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
            {
                // Capture stream may already be stopped or invalidated.
            }

            try
            {
                capture.Dispose();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
            {
                // Ignore COM teardown races.
            }
        }

        captureDevice?.Dispose();
    }

    private void OnMicCaptureDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (IsDisposed || !_micMeteringRequested || e.BytesRecorded <= 0)
        {
            return;
        }

        if (sender is not WasapiCapture capture || !ReferenceEquals(capture, _activeMicCapture))
        {
            return;
        }

        float linearPeak = AudioSampleLevelCalculator.ComputePeakLinear(
            e.Buffer.AsSpan(0, e.BytesRecorded),
            capture.WaveFormat);
        float targetLevel = AudioSampleLevelCalculator.LinearToMeterScalar(linearPeak);
        float currentLevel = BitConverter.Int32BitsToSingle(Volatile.Read(ref _captureLiveLevelBits));
        float smoothed = AudioSampleLevelCalculator.SmoothLevel(currentLevel, targetLevel);

        Volatile.Write(ref _captureLiveLevelBits, BitConverter.SingleToInt32Bits(smoothed));
        Volatile.Write(ref _lastCaptureFrameTicks, Environment.TickCount64);
    }

    private void OnMicCaptureRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (!ReferenceEquals(sender, _activeMicCapture))
        {
            return;
        }

        _captureRunning = false;
        Volatile.Write(ref _captureLiveLevelBits, 0);

        if (!IsDisposed)
        {
            _mtaDispatcher.EnqueueFireAndForget(() =>
            {
                if (ReferenceEquals(sender, _activeMicCapture))
                {
                    StopMicCaptureOnMta();
                }
            });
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
        catch (Exception ex) when (ex is COMException or InvalidCastException or ObjectDisposedException)
        {
            // Device may already be unplugged or COM proxy disconnected.
        }
        finally
        {
            handler = null;
            device.Dispose();
            device = null;
        }
    }

    private static string? TryGetDefaultEndpointIdOnMta(MMDeviceEnumerator enumerator, DataFlow flow)
    {
        try
        {
            using MMDevice defaultDevice = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return defaultDevice.ID;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void ScheduleRefreshFromNotification()
    {
        if (IsDisposed)
        {
            return;
        }

        _mtaDispatcher.EnqueueFireAndForget(() =>
        {
            try
            {
                RefreshTrackedDevicesOnMta();
                if (!IsDisposed)
                {
                    _ = Task.Run(() =>
                    {
                        if (!IsDisposed)
                        {
                            EndpointsChanged?.Invoke(this, EventArgs.Empty);
                        }
                    });
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ObjectDisposedException)
            {
                // Ignore transient COM races during rapid unplug/replug or shutdown.
            }
        });
    }

    private sealed class NotificationClient(WindowsAudioEndpointService owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
            SafeScheduleRefresh();

        public void OnDeviceAdded(string pwstrDeviceId) =>
            SafeScheduleRefresh();

        public void OnDeviceRemoved(string deviceId) =>
            SafeScheduleRefresh();

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) =>
            SafeScheduleRefresh();

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            // Property updates do not change active endpoint topology.
        }

        private void SafeScheduleRefresh()
        {
            try
            {
                owner.ScheduleRefreshFromNotification();
            }
            catch
            {
                // Never allow managed exceptions to unwind across native COM notification callbacks.
            }
        }
    }
}
