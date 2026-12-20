using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID wireless driver for HyperX Cloud Alpha Wireless
/// (VID 0x03F0, PID 0x098D, Usage 0xFF43:0x0202, Report ID 0x21, 31-byte interrupt reports).
/// </summary>
public sealed class CloudAlphaWirelessDriver
    : IHeadsetDriver,
      ISidetoneControl,
      IBatteryMonitor,
      IAutoPowerOffControl,
      IVoicePromptControl,
      IHardwareMicMuteMonitor,
      IBoomMicMonitor
{
    public const string DefaultDisplayName = "HyperX Cloud Alpha Wireless";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle |
        HeadsetCapabilities.BatteryStatus |
        HeadsetCapabilities.AutoPowerOff |
        HeadsetCapabilities.VoicePrompts |
        HeadsetCapabilities.HardwareMicMuteEvents |
        HeadsetCapabilities.BoomMicDetection;

    private static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DefaultFallbackPollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromMilliseconds(2000);

    private readonly IHidInterruptTransport _transport;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _fallbackPollInterval;
    private readonly TimeSpan _wakeRefreshDelay;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _telemetryGate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private HidInterruptSession? _session;
    private Timer? _pollTimer;
    private CancellationTokenSource? _wakeRefreshCts;
    private int _connectionState = (int)HeadsetConnectionState.Disconnected;
    private int _lastBatteryPercent = -1;
    private bool? _lastIsCharging;
    private int _hardwareMicMuted = -1; // -1 = unknown, 0 = unmuted, 1 = muted
    private int _boomMicAttached = -1;  // -1 = unknown/default connected, 0 = detached, 1 = attached
    private bool _sidetoneEnabled;
    private bool? _savedSidetoneEnabled;
    private int? _lastSleepTimerMinutes;
    private bool? _lastVoicePromptsEnabled;
    private int _wakeRefreshPending;
    private int _pollInFlight;
    private bool _shouldStayConnected;
    private bool _watcherSubscribed;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public CloudAlphaWirelessDriver(IHidTraceLogger? traceLogger = null)
        : this(
            new HidSharpInterruptTransport(),
            traceLogger,
            DefaultQueryTimeout,
            DefaultFallbackPollInterval,
            DefaultWakeRefreshDelay)
    {
    }

    internal CloudAlphaWirelessDriver(
        IHidInterruptTransport transport,
        IHidTraceLogger? traceLogger = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? fallbackPollInterval = null,
        TimeSpan? wakeRefreshDelay = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _traceLogger = traceLogger;
        _queryTimeout = queryTimeout ?? DefaultQueryTimeout;
        if (_queryTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(queryTimeout));
        }

        _fallbackPollInterval = fallbackPollInterval ?? DefaultFallbackPollInterval;
        _wakeRefreshDelay = wakeRefreshDelay ?? DefaultWakeRefreshDelay;
        if (_wakeRefreshDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(wakeRefreshDelay));
        }
    }

    public string DisplayName => DefaultDisplayName;

    public HeadsetCapabilities Capabilities => SupportedCapabilities;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.CloudAlphaWireless;

    public ushort? VendorId => CloudAlphaWirelessProtocol.VendorId;

    public ushort? ProductId => CloudAlphaWirelessProtocol.ProductId;

    public IReadOnlyList<int> SupportedAutoPowerOffMinutes => CloudAlphaWirelessProtocol.SupportedSleepTimerMinutes;

    public HeadsetConnectionState ConnectionState => (HeadsetConnectionState)Volatile.Read(ref _connectionState);

    public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;

    public bool? IsHardwareMicMuted => Volatile.Read(ref _hardwareMicMuted) switch
    {
        1 => true,
        0 => false,
        _ => null,
    };

    public bool? IsBoomMicAttached => Volatile.Read(ref _boomMicAttached) switch
    {
        1 => true,
        0 => false,
        _ => null,
    };

    internal bool? CachedIsCharging
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastIsCharging;
            }
        }
    }

    internal int? CachedSleepTimerMinutes
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastSleepTimerMinutes;
            }
        }
    }

    internal bool? CachedVoicePromptsEnabled
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastVoicePromptsEnabled;
            }
        }
    }

    internal bool? SavedSidetoneEnabled
    {
        get
        {
            lock (_telemetryGate)
            {
                return _savedSidetoneEnabled;
            }
        }
    }

    public event EventHandler<bool>? ConnectionChanged;

    public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

    public event EventHandler<int>? BatteryLevelChanged;

    public event EventHandler<BatteryStatus>? BatteryStatusChanged;

    public event EventHandler<bool>? HardwareMicMuteChanged;

    public event EventHandler<bool>? BoomMicAttachedChanged;

    public event EventHandler<bool>? SidetoneEnabledChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        HeadsetConnectionState? stateChangeToRaise = null;
        int? batteryLevelToRaise = null;
        BatteryStatus? batteryToRaise = null;
        bool? micMuteToRaise = null;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (_session is null ||
                !_transport.IsExactInterruptDevicePresent(
                    CloudAlphaWirelessProtocol.VendorId,
                    CloudAlphaWirelessProtocol.ProductId,
                    CloudAlphaWirelessProtocol.TargetUsagePage,
                    CloudAlphaWirelessProtocol.TargetUsage,
                    CloudAlphaWirelessProtocol.ReportLength,
                    CloudAlphaWirelessProtocol.ReportLength,
                    CloudAlphaWirelessProtocol.ReportId,
                    _session.DevicePath))
            {
                await CloseSessionLockedAsync().ConfigureAwait(false);

                if (!TryOpenSession(out HidInterruptSession? openedSession))
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                    throw new IOException(
                        $"HyperX Cloud Alpha Wireless HID receiver (VID 0x{CloudAlphaWirelessProtocol.VendorId:X4}, " +
                        $"PID 0x{CloudAlphaWirelessProtocol.ProductId:X4}, " +
                        $"Usage 0x{CloudAlphaWirelessProtocol.TargetUsagePage:X4}:0x{CloudAlphaWirelessProtocol.TargetUsage:X4}, " +
                        $"ReportLength {CloudAlphaWirelessProtocol.ReportLength}) was not found or could not be opened.");
                }

                _session = openedSession;
            }

            _shouldStayConnected = true;
            EnsureWatcherSubscribedLocked();

            HidInterruptSession activeSession = _session!;
            bool linked;
            try
            {
                byte[] linkRequest = CloudAlphaWirelessProtocol.BuildGetConnection();
                byte[] linkReply = await activeSession.QueryAsync(
                    linkRequest,
                    packet => CloudAlphaWirelessProtocol.IsReportMatch(
                        packet.Span,
                        CloudAlphaWirelessProtocol.CommandGetConnection),
                    _queryTimeout,
                    cancellationToken,
                    operationName: "CloudAlphaWireless.GetConnection").ConfigureAwait(false);

                linked = CloudAlphaWirelessProtocol.TryParseConnectionState(linkReply, out bool isConnected) && isConnected;
            }
            catch (TimeoutException)
            {
                linked = false;
            }
            catch (IOException)
            {
                await CloseSessionLockedAsync().ConfigureAwait(false);
                stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                throw;
            }

            if (!linked)
            {
                StopPollTimer();
                ResetTelemetryOnStandbyOrDisconnect();
                stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                return;
            }

            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
            StartPollTimer();

            (batteryLevelToRaise, batteryToRaise, micMuteToRaise) =
                await QueryInitialTelemetryBestEffortAsync(activeSession, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
            RaiseConnectionNotifications(stateChangeToRaise);
            RaiseTelemetryNotifications(batteryLevelToRaise, batteryToRaise, micMuteToRaise, null, null);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        bool lockAcquired = false;

        try
        {
            await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            _shouldStayConnected = false;
            UnsubscribeWatcherLocked();
            CancelWakeRefreshSafe();
            StopPollTimer();
            await CloseSessionLockedAsync().ConfigureAwait(false);
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal already tore down the driver.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }

            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    public async Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = CloudAlphaWirelessProtocol.BuildGetBattery();
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => CloudAlphaWirelessProtocol.IsReportMatch(
                packet.Span,
                CloudAlphaWirelessProtocol.CommandGetBattery),
            "CloudAlphaWireless.GetBattery",
            cancellationToken).ConfigureAwait(false);

        LogRawBatteryFrame(reply);

        if (!CloudAlphaWirelessProtocol.TryParseBatteryPercent(reply, out int percent))
        {
            throw new InvalidOperationException("Unexpected battery response from Cloud Alpha Wireless receiver.");
        }

        (int? levelChange, BatteryStatus? statusChange) = RecordBatteryLevel(percent);
        RaiseTelemetryNotifications(levelChange, statusChange, null, null, null);
        return percent;
    }

    public async Task<bool> IsChargingAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = CloudAlphaWirelessProtocol.BuildGetCharging();
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => CloudAlphaWirelessProtocol.IsReportMatch(
                packet.Span,
                CloudAlphaWirelessProtocol.CommandGetCharging),
            "CloudAlphaWireless.GetCharging",
            cancellationToken).ConfigureAwait(false);

        if (!CloudAlphaWirelessProtocol.TryParseChargingState(reply, out bool isCharging))
        {
            throw new InvalidOperationException("Unexpected charging status response from Cloud Alpha Wireless receiver.");
        }

        BatteryStatus? statusChange = RecordChargingState(isCharging);
        RaiseTelemetryNotifications(null, statusChange, null, null, null);
        return isCharging;
    }

    public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default)
    {
        _ = EnsureConnectedSession();
        cancellationToken.ThrowIfCancellationRequested();

        lock (_telemetryGate)
        {
            return Task.FromResult(_sidetoneEnabled);
        }
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = CloudAlphaWirelessProtocol.BuildSetSidetoneEnabled(enabled);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);

        bool changed;
        lock (_telemetryGate)
        {
            changed = _sidetoneEnabled != enabled;
            _sidetoneEnabled = enabled;
            _savedSidetoneEnabled = enabled;
        }

        if (changed)
        {
            SidetoneEnabledChanged?.Invoke(this, enabled);
        }
    }

    public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud Alpha Wireless sidetone is toggle-only over HID (no hardware gain level).");

    public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud Alpha Wireless sidetone is toggle-only over HID (no hardware gain level).");

    public async Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = CloudAlphaWirelessProtocol.BuildGetSleepTimer();
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => CloudAlphaWirelessProtocol.IsReportMatch(
                packet.Span,
                CloudAlphaWirelessProtocol.CommandGetSleepTimer),
            "CloudAlphaWireless.GetSleepTimer",
            cancellationToken).ConfigureAwait(false);

        if (!CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(reply, out int minutes))
        {
            throw new InvalidOperationException("Unexpected sleep timer response from Cloud Alpha Wireless receiver.");
        }

        lock (_telemetryGate)
        {
            _lastSleepTimerMinutes = minutes;
        }

        return minutes;
    }

    public async Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        int normalized = CloudAlphaWirelessProtocol.NormalizeSleepTimerMinutes(minutes);
        byte[] frame = CloudAlphaWirelessProtocol.BuildSetSleepTimer(normalized);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);

        lock (_telemetryGate)
        {
            _lastSleepTimerMinutes = normalized;
        }
    }

    public async Task<bool> GetVoicePromptsEnabledAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = CloudAlphaWirelessProtocol.BuildGetVoicePrompts();
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => CloudAlphaWirelessProtocol.IsReportMatch(
                packet.Span,
                CloudAlphaWirelessProtocol.CommandGetVoicePrompts),
            "CloudAlphaWireless.GetVoicePrompts",
            cancellationToken).ConfigureAwait(false);

        if (!CloudAlphaWirelessProtocol.TryParseVoicePromptsEnabled(reply, out bool enabled))
        {
            throw new InvalidOperationException("Unexpected voice prompts response from Cloud Alpha Wireless receiver.");
        }

        lock (_telemetryGate)
        {
            _lastVoicePromptsEnabled = enabled;
        }

        return enabled;
    }

    public async Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = CloudAlphaWirelessProtocol.BuildSetVoicePrompts(enabled);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);

        lock (_telemetryGate)
        {
            _lastVoicePromptsEnabled = enabled;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _disposeCts.Cancel();
        CancelWakeRefreshSafe();

        HeadsetConnectionState? stateChangeToRaise = null;
        bool lockAcquired = false;

        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            lockAcquired = true;

            _shouldStayConnected = false;
            UnsubscribeWatcherLocked();
            CancelWakeRefreshSafe();
            StopPollTimer();
            await CloseSessionLockedAsync().ConfigureAwait(false);
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
        }
        catch (ObjectDisposedException)
        {
            // Already disposed concurrently.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }

            _disposeCts.Dispose();
            _lifecycleLock.Dispose();
            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    private HidInterruptSession EnsureConnectedSession()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            throw new InvalidOperationException("HyperX Cloud Alpha Wireless headset is not connected.");
        }

        return session;
    }

    private async Task<byte[]> ExecuteQueryAsync(
        HidInterruptSession session,
        byte[] request,
        Func<ReadOnlyMemory<byte>, bool> matcher,
        string operationName,
        CancellationToken cancellationToken)
    {
        try
        {
            return await session.QueryAsync(
                request,
                matcher,
                _queryTimeout,
                cancellationToken,
                operationName).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            if (Volatile.Read(ref _wakeRefreshPending) != 0)
            {
                throw new InvalidOperationException("Headset is still waking from standby.", ex);
            }

            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (powered off or out of range).", ex);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ExecuteSendAsync(
        HidInterruptSession session,
        byte[] frame,
        CancellationToken cancellationToken)
    {
        try
        {
            await session.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task TransitionToStandbyAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        bool lockAcquired = false;

        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            lockAcquired = true;

            if (IsDisposed || Volatile.Read(ref _session) is null)
            {
                return;
            }

            CancelWakeRefreshSafe();
            StopPollTimer();
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal already tore down the driver.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }

            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    private async Task HandleTransportIoFailureAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        bool lockAcquired = false;

        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            lockAcquired = true;

            if (IsDisposed)
            {
                return;
            }

            CancelWakeRefreshSafe();
            StopPollTimer();
            await CloseSessionLockedAsync().ConfigureAwait(false);
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal already tore down the driver.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }

            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    private void OnSessionInputReportReceived(object? sender, ReadOnlyMemory<byte> report)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(report.Span, out var parsed))
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        int? batteryLevelToRaise = null;
        BatteryStatus? batteryStatusToRaise = null;
        bool? micMuteToRaise = null;
        bool? boomMicToRaise = null;
        bool? sidetoneToRaise = null;
        bool wokeFromStandby = false;

        switch (parsed.Kind)
        {
            case CloudAlphaWirelessProtocol.AlphaEventKind.PowerState:
                if (parsed.BoolValue)
                {
                    if (ConnectionState != HeadsetConnectionState.Connected)
                    {
                        stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                        StartPollTimer();
                    }

                    wokeFromStandby = true;
                }
                else
                {
                    CancelWakeRefreshSafe();
                    StopPollTimer();
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                }
                break;

            case CloudAlphaWirelessProtocol.AlphaEventKind.Charging:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimer();
                    wokeFromStandby = true;
                }

                batteryStatusToRaise = RecordChargingState(parsed.BoolValue);
                break;

            case CloudAlphaWirelessProtocol.AlphaEventKind.MicMute:
                micMuteToRaise = RecordMicMuteState(parsed.BoolValue);
                break;

            case CloudAlphaWirelessProtocol.AlphaEventKind.BoomMic:
                boomMicToRaise = RecordBoomMicState(parsed.BoolValue);
                break;

            case CloudAlphaWirelessProtocol.AlphaEventKind.Sidetone:
                lock (_telemetryGate)
                {
                    bool changed = _sidetoneEnabled != parsed.BoolValue;
                    _sidetoneEnabled = parsed.BoolValue;
                    _savedSidetoneEnabled = parsed.BoolValue;
                    if (changed)
                    {
                        sidetoneToRaise = parsed.BoolValue;
                    }
                }
                break;
        }

        if (wokeFromStandby && !IsDisposed)
        {
            ScheduleWakeTelemetryRefresh();
        }

        RaiseConnectionNotifications(stateChangeToRaise);
        RaiseTelemetryNotifications(batteryLevelToRaise, batteryStatusToRaise, micMuteToRaise, boomMicToRaise, sidetoneToRaise);
    }

    private void ScheduleWakeTelemetryRefresh()
    {
        CancellationTokenSource cts;
        lock (_telemetryGate)
        {
            if (IsDisposed)
            {
                return;
            }

            _wakeRefreshCts?.Cancel();
            _wakeRefreshCts?.Dispose();
            cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _wakeRefreshCts = cts;
            Volatile.Write(ref _wakeRefreshPending, 1);
        }

        _ = Task.Run(() => RefreshTelemetryAfterWakeAsync(cts));
    }

    private void CancelWakeRefreshSafe()
    {
        Volatile.Write(ref _wakeRefreshPending, 0);
        lock (_telemetryGate)
        {
            _wakeRefreshCts?.Cancel();
            _wakeRefreshCts?.Dispose();
            _wakeRefreshCts = null;
        }
    }

    private async Task RefreshTelemetryAfterWakeAsync(CancellationTokenSource cts)
    {
        CancellationToken cancellationToken = cts.Token;
        try
        {
            if (_wakeRefreshDelay > TimeSpan.Zero)
            {
                await Task.Delay(_wakeRefreshDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }

        lock (_telemetryGate)
        {
            if (ReferenceEquals(_wakeRefreshCts, cts))
            {
                Volatile.Write(ref _wakeRefreshPending, 0);
            }
            else
            {
                return;
            }
        }

        HidInterruptSession? session = Volatile.Read(ref _session);
        if (IsDisposed || cancellationToken.IsCancellationRequested || session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        (int? level, BatteryStatus? status, bool? micMute) =
            await QueryInitialTelemetryBestEffortAsync(session, cancellationToken).ConfigureAwait(false);

        bool? sidetoneToRaise = null;
        bool? savedSidetone;
        lock (_telemetryGate)
        {
            savedSidetone = _savedSidetoneEnabled;
        }

        if (savedSidetone.HasValue && !cancellationToken.IsCancellationRequested && !IsDisposed)
        {
            try
            {
                byte[] frame = CloudAlphaWirelessProtocol.BuildSetSidetoneEnabled(savedSidetone.Value);
                await session.SendAsync(frame, cancellationToken).ConfigureAwait(false);

                lock (_telemetryGate)
                {
                    if (_sidetoneEnabled != savedSidetone.Value)
                    {
                        _sidetoneEnabled = savedSidetone.Value;
                        sidetoneToRaise = savedSidetone.Value;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort sidetone re-apply on wake.
            }
        }

        if (!cancellationToken.IsCancellationRequested && !IsDisposed)
        {
            RaiseTelemetryNotifications(level, status, micMute, null, sidetoneToRaise);
        }
    }

    private async Task<(int? BatteryLevel, BatteryStatus? BatteryStatus, bool? MicMute)> QueryInitialTelemetryBestEffortAsync(
        HidInterruptSession session,
        CancellationToken cancellationToken)
    {
        int? batteryLevel = null;
        BatteryStatus? batteryStatus = null;
        bool? micMute = null;

        try
        {
            byte[] batReply = await session.QueryAsync(
                CloudAlphaWirelessProtocol.BuildGetBattery(),
                p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetBattery),
                _queryTimeout,
                cancellationToken,
                "CloudAlphaWireless.GetBattery").ConfigureAwait(false);

            LogRawBatteryFrame(batReply);

            if (CloudAlphaWirelessProtocol.TryParseBatteryPercent(batReply, out int percent))
            {
                (batteryLevel, batteryStatus) = RecordBatteryLevel(percent);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial battery read.
        }

        try
        {
            byte[] chgReply = await session.QueryAsync(
                CloudAlphaWirelessProtocol.BuildGetCharging(),
                p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetCharging),
                _queryTimeout,
                cancellationToken,
                "CloudAlphaWireless.GetCharging").ConfigureAwait(false);

            if (CloudAlphaWirelessProtocol.TryParseChargingState(chgReply, out bool isCharging))
            {
                BatteryStatus? chgStatus = RecordChargingState(isCharging);
                if (chgStatus is not null)
                {
                    batteryStatus = chgStatus;
                }
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial charging read.
        }

        try
        {
            byte[] muteReply = await session.QueryAsync(
                CloudAlphaWirelessProtocol.BuildGetMicMute(),
                p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetMicMute),
                _queryTimeout,
                cancellationToken,
                "CloudAlphaWireless.GetMicMute").ConfigureAwait(false);

            if (CloudAlphaWirelessProtocol.TryParseMicMute(muteReply, out bool muted))
            {
                micMute = RecordMicMuteState(muted);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial mic mute read.
        }

        try
        {
            byte[] sleepReply = await session.QueryAsync(
                CloudAlphaWirelessProtocol.BuildGetSleepTimer(),
                p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetSleepTimer),
                _queryTimeout,
                cancellationToken,
                "CloudAlphaWireless.GetSleepTimer").ConfigureAwait(false);

            if (CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(sleepReply, out int minutes))
            {
                lock (_telemetryGate)
                {
                    _lastSleepTimerMinutes = minutes;
                }
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial sleep timer read.
        }

        try
        {
            byte[] promptsReply = await session.QueryAsync(
                CloudAlphaWirelessProtocol.BuildGetVoicePrompts(),
                p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetVoicePrompts),
                _queryTimeout,
                cancellationToken,
                "CloudAlphaWireless.GetVoicePrompts").ConfigureAwait(false);

            if (CloudAlphaWirelessProtocol.TryParseVoicePromptsEnabled(promptsReply, out bool enabled))
            {
                lock (_telemetryGate)
                {
                    _lastVoicePromptsEnabled = enabled;
                }
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial voice prompts read.
        }

        return (batteryLevel, batteryStatus, micMute);
    }

    private void LogRawBatteryFrame(byte[] reply)
    {
        string hex = CloudAlphaWirelessProtocol.FormatHexFrame(reply);
        string message = $"DEBUG Battery 0x0B raw frame ({reply.Length}B): {hex}";
        Debug.WriteLine($"[CloudAlphaWireless] {message}");
        _traceLogger?.LogInfo($"{DisplayName} (0x{CloudAlphaWirelessProtocol.ProductId:X4})", message);
    }

    private void OnSessionStreamFaulted(object? sender, Exception ex)
    {
        if (IsDisposed)
        {
            return;
        }

        _ = Task.Run(HandleTransportIoFailureAsync);
    }

    private void OnTransportDevicesChanged(object? sender, EventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        _ = Task.Run(() => HandleDeviceListChangedAsync(_disposeCts.Token));
    }

    private async Task HandleDeviceListChangedAsync(CancellationToken cancellationToken)
    {
        HeadsetConnectionState? stateChangeToRaise = null;
        bool lockAcquired = false;
        bool shouldRefreshOnConnect = false;
        HidInterruptSession? connectedSession = null;

        try
        {
            await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            if (IsDisposed || !_shouldStayConnected)
            {
                return;
            }

            if (_session is not null)
            {
                bool stillPresent = _transport.IsExactInterruptDevicePresent(
                    CloudAlphaWirelessProtocol.VendorId,
                    CloudAlphaWirelessProtocol.ProductId,
                    CloudAlphaWirelessProtocol.TargetUsagePage,
                    CloudAlphaWirelessProtocol.TargetUsage,
                    CloudAlphaWirelessProtocol.ReportLength,
                    CloudAlphaWirelessProtocol.ReportLength,
                    CloudAlphaWirelessProtocol.ReportId,
                    _session.DevicePath);

                if (!stillPresent)
                {
                    CancelWakeRefreshSafe();
                    StopPollTimer();
                    await CloseSessionLockedAsync().ConfigureAwait(false);
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                }
            }
            else if (TryOpenSession(out HidInterruptSession? reconnectedSession))
            {
                _session = reconnectedSession;

                bool linked;
                try
                {
                    byte[] reply = await reconnectedSession.QueryAsync(
                        CloudAlphaWirelessProtocol.BuildGetConnection(),
                        p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetConnection),
                        _queryTimeout,
                        cancellationToken,
                        "CloudAlphaWireless.GetConnection").ConfigureAwait(false);

                    linked = CloudAlphaWirelessProtocol.TryParseConnectionState(reply, out bool isConnected) && isConnected;
                }
                catch (TimeoutException)
                {
                    linked = false;
                }

                if (linked)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimer();
                    shouldRefreshOnConnect = true;
                    connectedSession = reconnectedSession;
                }
                else
                {
                    StopPollTimer();
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Driver is being disposed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StopPollTimer();
            await CloseSessionLockedAsync().ConfigureAwait(false);
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }

            RaiseConnectionNotifications(stateChangeToRaise);
        }

        if (shouldRefreshOnConnect && connectedSession is not null && !IsDisposed)
        {
            (int? level, BatteryStatus? status, bool? mute) =
                await QueryInitialTelemetryBestEffortAsync(connectedSession, cancellationToken).ConfigureAwait(false);
            RaiseTelemetryNotifications(level, status, mute, null, null);
        }
    }

    private bool TryOpenSession([NotNullWhen(true)] out HidInterruptSession? session)
    {
        if (_transport.TryOpenExactInterruptStream(
                CloudAlphaWirelessProtocol.VendorId,
                CloudAlphaWirelessProtocol.ProductId,
                CloudAlphaWirelessProtocol.TargetUsagePage,
                CloudAlphaWirelessProtocol.TargetUsage,
                CloudAlphaWirelessProtocol.ReportLength,
                CloudAlphaWirelessProtocol.ReportLength,
                CloudAlphaWirelessProtocol.ReportId,
                out IHidInterruptStream? stream))
        {
            var created = new HidInterruptSession(
                stream,
                _traceLogger,
                $"{DisplayName} (0x{CloudAlphaWirelessProtocol.ProductId:X4})");
            created.InputReportReceived += OnSessionInputReportReceived;
            created.StreamFaulted += OnSessionStreamFaulted;
            session = created;
            return true;
        }

        session = null;
        return false;
    }

    private async Task CloseSessionLockedAsync()
    {
        HidInterruptSession? session = _session;
        _session = null;

        if (session is null)
        {
            return;
        }

        session.InputReportReceived -= OnSessionInputReportReceived;
        session.StreamFaulted -= OnSessionStreamFaulted;
        await session.DisposeAsync().ConfigureAwait(false);
    }

    private void EnsureWatcherSubscribedLocked()
    {
        if (!_watcherSubscribed)
        {
            _transport.DevicesChanged += OnTransportDevicesChanged;
            _watcherSubscribed = true;
        }
    }

    private void UnsubscribeWatcherLocked()
    {
        if (_watcherSubscribed)
        {
            _transport.DevicesChanged -= OnTransportDevicesChanged;
            _watcherSubscribed = false;
        }
    }

    private void StartPollTimer()
    {
        if (_fallbackPollInterval <= TimeSpan.Zero || _fallbackPollInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        lock (_telemetryGate)
        {
            if (IsDisposed)
            {
                return;
            }

            var pollTimer = _pollTimer ??= new Timer(OnFallbackPollTimerTick, null, _fallbackPollInterval, _fallbackPollInterval);
            pollTimer.Change(_fallbackPollInterval, _fallbackPollInterval);
        }
    }

    private void StopPollTimer()
    {
        lock (_telemetryGate)
        {
            _pollTimer?.Dispose();
            _pollTimer = null;
        }
    }

    private void OnFallbackPollTimerTick(object? state)
    {
        if (IsDisposed || ConnectionState != HeadsetConnectionState.Connected || Volatile.Read(ref _wakeRefreshPending) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _pollInFlight, 1) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                HidInterruptSession? session = Volatile.Read(ref _session);
                if (IsDisposed || session is null || ConnectionState != HeadsetConnectionState.Connected)
                {
                    return;
                }

                byte[] reply = await session.QueryAsync(
                    CloudAlphaWirelessProtocol.BuildGetBattery(),
                    p => CloudAlphaWirelessProtocol.IsReportMatch(p.Span, CloudAlphaWirelessProtocol.CommandGetBattery),
                    _queryTimeout,
                    _disposeCts.Token,
                    "CloudAlphaWireless.PollBattery").ConfigureAwait(false);

                LogRawBatteryFrame(reply);

                if (CloudAlphaWirelessProtocol.TryParseBatteryPercent(reply, out int percent))
                {
                    (int? level, BatteryStatus? status) = RecordBatteryLevel(percent);
                    RaiseTelemetryNotifications(level, status, null, null, null);
                }
            }
            catch (TimeoutException)
            {
                if (Volatile.Read(ref _wakeRefreshPending) == 0)
                {
                    await TransitionToStandbyAsync().ConfigureAwait(false);
                }
            }
            catch (IOException)
            {
                await HandleTransportIoFailureAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // Ignore shutdown races.
            }
            finally
            {
                Interlocked.Exchange(ref _pollInFlight, 0);
            }
        });
    }

    private (int? Level, BatteryStatus? Status) RecordBatteryLevel(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        lock (_telemetryGate)
        {
            bool levelChanged = _lastBatteryPercent != clamped;
            _lastBatteryPercent = clamped;
            if (!levelChanged)
            {
                return (null, null);
            }

            return (clamped, new BatteryStatus(clamped, _lastIsCharging ?? false));
        }
    }

    private BatteryStatus? RecordChargingState(bool isCharging)
    {
        lock (_telemetryGate)
        {
            bool changed = !_lastIsCharging.HasValue || _lastIsCharging.Value != isCharging;
            _lastIsCharging = isCharging;
            if (!changed || _lastBatteryPercent < 0)
            {
                return null;
            }

            return new BatteryStatus(_lastBatteryPercent, isCharging);
        }
    }

    private bool? RecordMicMuteState(bool muted)
    {
        int next = muted ? 1 : 0;
        int prev = Interlocked.Exchange(ref _hardwareMicMuted, next);
        return prev != next ? muted : null;
    }

    private bool? RecordBoomMicState(bool attached)
    {
        int next = attached ? 1 : 0;
        int prev = Interlocked.Exchange(ref _boomMicAttached, next);
        return prev != next ? attached : null;
    }

    private void ResetTelemetryOnStandbyOrDisconnect()
    {
        lock (_telemetryGate)
        {
            _lastBatteryPercent = -1;
            _lastIsCharging = null;
            _lastSleepTimerMinutes = null;
            _lastVoicePromptsEnabled = null;
            _sidetoneEnabled = false;
        }

        Interlocked.Exchange(ref _hardwareMicMuted, -1);
        Interlocked.Exchange(ref _boomMicAttached, -1);
    }

    private HeadsetConnectionState? UpdateConnectionState(HeadsetConnectionState nextState)
    {
        int prev = Interlocked.Exchange(ref _connectionState, (int)nextState);
        return prev != (int)nextState ? nextState : null;
    }

    private void RaiseConnectionNotifications(HeadsetConnectionState? newState)
    {
        if (!newState.HasValue)
        {
            return;
        }

        ConnectionChanged?.Invoke(this, newState.Value == HeadsetConnectionState.Connected);
        ConnectionStateChanged?.Invoke(this, newState.Value);
    }

    private void RaiseTelemetryNotifications(
        int? batteryLevel,
        BatteryStatus? batteryStatus,
        bool? micMute,
        bool? boomMicAttached,
        bool? sidetoneEnabled)
    {
        if (batteryLevel.HasValue)
        {
            BatteryLevelChanged?.Invoke(this, batteryLevel.Value);
        }

        if (batteryStatus is not null)
        {
            BatteryStatusChanged?.Invoke(this, batteryStatus);
        }

        if (micMute.HasValue)
        {
            HardwareMicMuteChanged?.Invoke(this, micMute.Value);
        }

        if (boomMicAttached.HasValue)
        {
            BoomMicAttachedChanged?.Invoke(this, boomMicAttached.Value);
        }

        if (sidetoneEnabled.HasValue)
        {
            SidetoneEnabledChanged?.Invoke(this, sidetoneEnabled.Value);
        }
    }
}
