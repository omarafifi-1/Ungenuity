using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID wireless driver for HyperX Cloud III Wireless (VID 0x03F0, PID 0x05B7 / 0x0C9D, Usage 0xFF13:0x0001).
/// Protocol attribution (MIT): HyperHeadset (cloud_iii_wireless.rs) and HyperXWM (TrayApp.cs).
/// </summary>
public sealed class Cloud3WirelessDriver
    : IHeadsetDriver,
      ISidetoneControl,
      IBatteryMonitor,
      IAutoPowerOffControl,
      IHardwareMicMuteMonitor
{
    public const string DefaultDisplayName = "HyperX Cloud III Wireless";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle |
        HeadsetCapabilities.SidetoneLevel |
        HeadsetCapabilities.BatteryStatus |
        HeadsetCapabilities.AutoPowerOff |
        HeadsetCapabilities.HardwareMicMuteEvents;

    private static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DefaultFallbackPollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultSidetoneReadbackDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromMilliseconds(400);

    private readonly IHidInterruptTransport _transport;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly IReadOnlyList<ushort> _candidateProductIds;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _fallbackPollInterval;
    private readonly TimeSpan _sidetoneReadbackDelay;
    private readonly TimeSpan _wakeRefreshDelay;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _telemetryGate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private HidInterruptSession? _session;
    private ushort? _activeProductId;
    private Timer? _pollTimer;
    private CancellationTokenSource? _wakeRefreshCts;
    private int _connectionState = (int)HeadsetConnectionState.Disconnected;
    private int _lastBatteryPercent = -1;
    private bool? _lastIsCharging;
    private int _lastSidetoneLevelPercent = -1;
    private int _hardwareMicMuted = -1; // -1 = unknown, 0 = unmuted, 1 = muted
    private int _pollInFlight;
    private bool _shouldStayConnected;
    private bool _watcherSubscribed;
    private bool _disposed;

    public Cloud3WirelessDriver(ushort? preferredProductId = null, IHidTraceLogger? traceLogger = null)
        : this(
            new HidSharpInterruptTransport(),
            preferredProductId,
            traceLogger,
            DefaultQueryTimeout,
            DefaultFallbackPollInterval,
            DefaultSidetoneReadbackDelay,
            DefaultWakeRefreshDelay)
    {
    }

    internal Cloud3WirelessDriver(
        IHidInterruptTransport transport,
        ushort? preferredProductId = null,
        IHidTraceLogger? traceLogger = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? fallbackPollInterval = null,
        TimeSpan? sidetoneReadbackDelay = null,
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
        _sidetoneReadbackDelay = sidetoneReadbackDelay ?? DefaultSidetoneReadbackDelay;
        if (_sidetoneReadbackDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sidetoneReadbackDelay));
        }

        _wakeRefreshDelay = wakeRefreshDelay ?? DefaultWakeRefreshDelay;
        if (_wakeRefreshDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(wakeRefreshDelay));
        }

        _candidateProductIds = BuildCandidateProductIds(preferredProductId);
    }

    public string DisplayName => DefaultDisplayName;

    public HeadsetCapabilities Capabilities => SupportedCapabilities;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wireless;

    public ushort? VendorId => Cloud3WirelessPacketBuilder.VendorId;

    public ushort? ProductId => _activeProductId ?? _candidateProductIds[0];

    public SidetoneGainRange SidetoneGainRange => SidetoneGainRange.DiscreteSteps0To5;

    public HeadsetConnectionState ConnectionState => (HeadsetConnectionState)Volatile.Read(ref _connectionState);

    public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;

    public bool? IsHardwareMicMuted => Volatile.Read(ref _hardwareMicMuted) switch
    {
        1 => true,
        0 => false,
        _ => null,
    };

    internal int? CachedSidetoneLevelPercent
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastSidetoneLevelPercent >= 0 ? _lastSidetoneLevelPercent : null;
            }
        }
    }

    public event EventHandler<bool>? ConnectionChanged;

    public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

    public event EventHandler<int>? BatteryLevelChanged;

    public event EventHandler<BatteryStatus>? BatteryStatusChanged;

    public event EventHandler<bool>? HardwareMicMuteChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        HeadsetConnectionState? stateChangeToRaise = null;
        BatteryStatus? batteryToRaise = null;
        int? batteryLevelToRaise = null;
        bool? micMuteToRaise = null;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_session is null || !_activeProductId.HasValue ||
                !_transport.IsInterruptDevicePresent(
                    Cloud3WirelessPacketBuilder.VendorId,
                    _activeProductId.Value,
                    Cloud3WirelessPacketBuilder.TargetUsagePage,
                    Cloud3WirelessPacketBuilder.TargetUsage,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.ReportId,
                    _session.DevicePath))
            {
                await CloseSessionLockedAsync().ConfigureAwait(false);

                if (!TryOpenSession(out HidInterruptSession? openedSession, out ushort openedPid))
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                    throw new IOException(
                        $"HyperX Cloud III Wireless HID receiver (VID 0x{Cloud3WirelessPacketBuilder.VendorId:X4}, " +
                        $"Usage 0x{Cloud3WirelessPacketBuilder.TargetUsagePage:X4}:0x{Cloud3WirelessPacketBuilder.TargetUsage:X4}) " +
                        "was not found or could not be opened.");
                }

                _session = openedSession;
                _activeProductId = openedPid;
            }

            _shouldStayConnected = true;
            EnsureWatcherSubscribedLocked();

            HidInterruptSession activeSession = _session!;
            bool linked;
            try
            {
                byte[] linkRequest = Cloud3WirelessPacketBuilder.BuildGetWirelessStatus(activeSession.MaxOutputReportLength);
                byte[] linkReply = await activeSession.QueryAsync(
                    linkRequest,
                    packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetWirelessStatus),
                    _queryTimeout,
                    cancellationToken,
                    operationName: "Cloud3Wireless.GetLinkStatus").ConfigureAwait(false);

                linked = Cloud3WirelessPacketBuilder.TryParseWirelessStatus(linkReply, out bool isConnected) && isConnected;
            }
            catch (TimeoutException)
            {
                // Dongle stream is open, but headset is powered off or out of range.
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
                StopPollTimerLocked();
                ResetTelemetryOnStandbyOrDisconnect();
                stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                return;
            }

            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
            StartPollTimerLocked();

            (batteryLevelToRaise, batteryToRaise, micMuteToRaise) =
                await QueryInitialTelemetryBestEffortAsync(activeSession, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
            RaiseConnectionNotifications(stateChangeToRaise);
            RaiseTelemetryNotifications(batteryLevelToRaise, batteryToRaise, micMuteToRaise);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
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
            StopPollTimerLocked();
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
        byte[] request = Cloud3WirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetBattery),
            "Cloud3Wireless.GetBattery",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3WirelessPacketBuilder.TryParseBatteryPercent(reply, out int percent))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (invalid or unavailable battery reading).");
        }

        (int? levelChange, BatteryStatus? statusChange) = RecordBatteryLevel(percent);
        RaiseTelemetryNotifications(levelChange, statusChange, null);
        return percent;
    }

    public async Task<bool> IsChargingAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3WirelessPacketBuilder.BuildGetCharging(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetCharging),
            "Cloud3Wireless.GetCharging",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3WirelessPacketBuilder.TryParseChargingStatus(reply, out bool isCharging, out _))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (charging status unavailable).");
        }

        BatteryStatus? statusChange = RecordChargingState(isCharging);
        RaiseTelemetryNotifications(null, statusChange, null);
        return isCharging;
    }

    public async Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3WirelessPacketBuilder.BuildGetSidetoneEnabled(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetSidetoneToggle),
            "Cloud3Wireless.GetSidetoneEnabled",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3WirelessPacketBuilder.TryParseSidetoneEnabled(reply, out bool enabled))
        {
            throw new InvalidOperationException("Unexpected sidetone response from Cloud III Wireless receiver.");
        }

        return enabled;
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud3WirelessPacketBuilder.BuildSetSidetoneEnabled(enabled, session.MaxOutputReportLength);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3WirelessPacketBuilder.BuildGetSidetoneVolume(session.MaxOutputReportLength);

        // The 0x05B7/0x0C9D dongle serves a 1-query lazy cache on GET 0x88: query #1 triggers
        // the RF refresh and query #2 returns the settled hardware value.
        _ = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume),
            "Cloud3Wireless.GetSidetoneLevel.Prime",
            cancellationToken).ConfigureAwait(false);

        if (_sidetoneReadbackDelay > TimeSpan.Zero)
        {
            await Task.Delay(_sidetoneReadbackDelay, cancellationToken).ConfigureAwait(false);
        }

        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume),
            "Cloud3Wireless.GetSidetoneLevel",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3WirelessPacketBuilder.TryParseSidetoneVolumePercent(reply, out int percent))
        {
            throw new InvalidOperationException("Unexpected sidetone level response from Cloud III Wireless receiver.");
        }

        RecordSidetoneLevelPercent(percent);
        return percent;
    }

    public async Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte step = Cloud3WirelessPacketBuilder.PercentToSidetoneVolume(level);
        byte[] frame = Cloud3WirelessPacketBuilder.BuildSetSidetoneVolumeClamped(step, session.MaxOutputReportLength);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);
        RecordSidetoneLevelPercent(Cloud3WirelessPacketBuilder.SidetoneVolumeToPercent(step));
    }

    public async Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3WirelessPacketBuilder.BuildGetAutoPowerOff(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3WirelessPacketBuilder.IsReportMatch(packet.Span, Cloud3WirelessPacketBuilder.CommandGetAutoPowerOff),
            "Cloud3Wireless.GetAutoPowerOff",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3WirelessPacketBuilder.TryParseAutoPowerOffMinutes(reply, out int minutes))
        {
            throw new InvalidOperationException("Unexpected auto power-off response from Cloud III Wireless receiver.");
        }

        return minutes;
    }

    public async Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud3WirelessPacketBuilder.BuildSetAutoPowerOff(minutes, session.MaxOutputReportLength);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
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
            StopPollTimerLocked();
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
        ObjectDisposedException.ThrowIf(_disposed, this);

        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            throw new InvalidOperationException("HyperX Cloud III Wireless headset is not connected.");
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
        if (_disposed)
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || Volatile.Read(ref _session) is null)
            {
                return;
            }

            CancelWakeRefreshSafe();
            StopPollTimerLocked();
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
        }
        finally
        {
            _lifecycleLock.Release();
            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    private async Task HandleTransportIoFailureAsync()
    {
        if (_disposed)
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            CancelWakeRefreshSafe();
            StopPollTimerLocked();
            await CloseSessionLockedAsync().ConfigureAwait(false);
            ResetTelemetryOnStandbyOrDisconnect();
            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
        }
        finally
        {
            _lifecycleLock.Release();
            RaiseConnectionNotifications(stateChangeToRaise);
        }
    }

    private void OnSessionInputReportReceived(object? sender, ReadOnlyMemory<byte> report)
    {
        if (_disposed)
        {
            return;
        }

        if (!Cloud3WirelessPacketBuilder.TryParseUnsolicitedEvent(report.Span, out var parsed))
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        int? batteryLevelToRaise = null;
        BatteryStatus? batteryStatusToRaise = null;
        bool? micMuteToRaise = null;
        bool wokeFromStandby = false;

        switch (parsed.Kind)
        {
            case Cloud3WirelessPacketBuilder.WirelessEventKind.WirelessStatus:
                if (parsed.BoolValue)
                {
                    if (ConnectionState != HeadsetConnectionState.Connected)
                    {
                        stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                        StartPollTimerSafe();
                        wokeFromStandby = true;
                    }
                }
                else
                {
                    CancelWakeRefreshSafe();
                    StopPollTimerSafe();
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                }
                break;

            case Cloud3WirelessPacketBuilder.WirelessEventKind.Battery:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimerSafe();
                    wokeFromStandby = true;
                }

                (batteryLevelToRaise, batteryStatusToRaise) = RecordBatteryLevel(parsed.IntValue);
                break;

            case Cloud3WirelessPacketBuilder.WirelessEventKind.Charging:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimerSafe();
                    wokeFromStandby = true;
                }

                batteryStatusToRaise = RecordChargingState(parsed.BoolValue);
                break;

            case Cloud3WirelessPacketBuilder.WirelessEventKind.MicMute:
                micMuteToRaise = RecordMicMuteState(parsed.BoolValue);
                break;
        }

        RaiseConnectionNotifications(stateChangeToRaise);
        RaiseTelemetryNotifications(batteryLevelToRaise, batteryStatusToRaise, micMuteToRaise);

        if (wokeFromStandby && !_disposed)
        {
            ScheduleWakeTelemetryRefresh();
        }
    }

    private void ScheduleWakeTelemetryRefresh()
    {
        CancellationTokenSource cts;
        lock (_telemetryGate)
        {
            if (_disposed)
            {
                return;
            }

            _wakeRefreshCts?.Cancel();
            _wakeRefreshCts?.Dispose();
            cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _wakeRefreshCts = cts;
        }

        _ = Task.Run(() => RefreshTelemetryAfterWakeAsync(cts.Token));
    }

    private void CancelWakeRefreshSafe()
    {
        lock (_telemetryGate)
        {
            _wakeRefreshCts?.Cancel();
            _wakeRefreshCts?.Dispose();
            _wakeRefreshCts = null;
        }
    }

    private async Task RefreshTelemetryAfterWakeAsync(CancellationToken cancellationToken)
    {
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

        HidInterruptSession? session = Volatile.Read(ref _session);
        if (_disposed || cancellationToken.IsCancellationRequested || session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        (int? level, BatteryStatus? status, bool? micMute) =
            await QueryInitialTelemetryBestEffortAsync(session, cancellationToken).ConfigureAwait(false);
        if (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            RaiseTelemetryNotifications(level, status, micMute);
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
                Cloud3WirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength),
                p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetBattery),
                _queryTimeout,
                cancellationToken,
                "Cloud3Wireless.GetBattery").ConfigureAwait(false);

            if (Cloud3WirelessPacketBuilder.TryParseBatteryPercent(batReply, out int percent))
            {
                (batteryLevel, batteryStatus) = RecordBatteryLevel(percent);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial battery read; fallback poll and async events will populate if needed.
        }

        try
        {
            byte[] chgReply = await session.QueryAsync(
                Cloud3WirelessPacketBuilder.BuildGetCharging(session.MaxOutputReportLength),
                p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetCharging),
                _queryTimeout,
                cancellationToken,
                "Cloud3Wireless.GetCharging").ConfigureAwait(false);

            if (Cloud3WirelessPacketBuilder.TryParseChargingStatus(chgReply, out bool isCharging, out _))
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
                Cloud3WirelessPacketBuilder.BuildGetMicMute(session.MaxOutputReportLength),
                p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetMicMute),
                _queryTimeout,
                cancellationToken,
                "Cloud3Wireless.GetMicMute").ConfigureAwait(false);

            if (Cloud3WirelessPacketBuilder.TryParseMicMute(muteReply, out bool muted))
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
            byte[] stVolReply = await session.QueryAsync(
                Cloud3WirelessPacketBuilder.BuildGetSidetoneVolume(session.MaxOutputReportLength),
                p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume),
                _queryTimeout,
                cancellationToken,
                "Cloud3Wireless.GetSidetoneLevel").ConfigureAwait(false);

            if (Cloud3WirelessPacketBuilder.TryParseSidetoneVolumePercent(stVolReply, out int stPercent))
            {
                RecordSidetoneLevelPercent(stPercent);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial sidetone volume read.
        }

        return (batteryLevel, batteryStatus, micMute);
    }

    private void OnSessionStreamFaulted(object? sender, Exception ex)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(HandleTransportIoFailureAsync);
    }

    private void OnTransportDevicesChanged(object? sender, EventArgs e)
    {
        if (_disposed)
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

            if (_disposed || !_shouldStayConnected)
            {
                return;
            }

            if (_session is not null && _activeProductId.HasValue)
            {
                bool stillPresent = _transport.IsInterruptDevicePresent(
                    Cloud3WirelessPacketBuilder.VendorId,
                    _activeProductId.Value,
                    Cloud3WirelessPacketBuilder.TargetUsagePage,
                    Cloud3WirelessPacketBuilder.TargetUsage,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.ReportId,
                    _session.DevicePath);

                if (!stillPresent)
                {
                    StopPollTimerLocked();
                    await CloseSessionLockedAsync().ConfigureAwait(false);
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                }
            }
            else if (TryOpenSession(out HidInterruptSession? reconnectedSession, out ushort pid))
            {
                _session = reconnectedSession;
                _activeProductId = pid;

                bool linked;
                try
                {
                    byte[] reply = await reconnectedSession.QueryAsync(
                        Cloud3WirelessPacketBuilder.BuildGetWirelessStatus(reconnectedSession.MaxOutputReportLength),
                        p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetWirelessStatus),
                        _queryTimeout,
                        cancellationToken,
                        "Cloud3Wireless.GetLinkStatus").ConfigureAwait(false);

                    linked = Cloud3WirelessPacketBuilder.TryParseWirelessStatus(reply, out bool isConnected) && isConnected;
                }
                catch (TimeoutException)
                {
                    linked = false;
                }

                if (linked)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimerLocked();
                    shouldRefreshOnConnect = true;
                    connectedSession = reconnectedSession;
                }
                else
                {
                    StopPollTimerLocked();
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
            StopPollTimerLocked();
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

        if (shouldRefreshOnConnect && connectedSession is not null && !_disposed)
        {
            (int? level, BatteryStatus? status, bool? mute) =
                await QueryInitialTelemetryBestEffortAsync(connectedSession, cancellationToken).ConfigureAwait(false);
            RaiseTelemetryNotifications(level, status, mute);
        }
    }

    private bool TryOpenSession([NotNullWhen(true)] out HidInterruptSession? session, out ushort productId)
    {
        foreach (ushort pid in _candidateProductIds)
        {
            if (_transport.TryOpenInterruptStream(
                    Cloud3WirelessPacketBuilder.VendorId,
                    pid,
                    Cloud3WirelessPacketBuilder.TargetUsagePage,
                    Cloud3WirelessPacketBuilder.TargetUsage,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.MinFrameLength,
                    Cloud3WirelessPacketBuilder.ReportId,
                    out IHidInterruptStream? stream))
            {
                var created = new HidInterruptSession(stream, _traceLogger, $"{DisplayName} (0x{pid:X4})");
                created.InputReportReceived += OnSessionInputReportReceived;
                created.StreamFaulted += OnSessionStreamFaulted;
                session = created;
                productId = pid;
                return true;
            }
        }

        session = null;
        productId = 0;
        return false;
    }

    private async Task CloseSessionLockedAsync()
    {
        HidInterruptSession? session = _session;
        _session = null;
        _activeProductId = null;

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

    private void StartPollTimerLocked()
    {
        if (_disposed || _fallbackPollInterval <= TimeSpan.Zero || _fallbackPollInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        var pollTimer = _pollTimer ??= new Timer(OnFallbackPollTimerTick, null, _fallbackPollInterval, _fallbackPollInterval);
        pollTimer.Change(_fallbackPollInterval, _fallbackPollInterval);
    }

    private void StopPollTimerLocked()
    {
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    private void StartPollTimerSafe()
    {
        if (_disposed || _fallbackPollInterval <= TimeSpan.Zero || _fallbackPollInterval == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        lock (_telemetryGate)
        {
            StartPollTimerLocked();
        }
    }

    private void StopPollTimerSafe()
    {
        lock (_telemetryGate)
        {
            StopPollTimerLocked();
        }
    }

    private void OnFallbackPollTimerTick(object? state)
    {
        if (_disposed || ConnectionState != HeadsetConnectionState.Connected)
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
                if (_disposed || session is null || ConnectionState != HeadsetConnectionState.Connected)
                {
                    return;
                }

                byte[] reply = await session.QueryAsync(
                    Cloud3WirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength),
                    p => Cloud3WirelessPacketBuilder.IsReportMatch(p.Span, Cloud3WirelessPacketBuilder.CommandGetBattery),
                    _queryTimeout,
                    _disposeCts.Token,
                    "Cloud3Wireless.PollBattery").ConfigureAwait(false);

                if (Cloud3WirelessPacketBuilder.TryParseBatteryPercent(reply, out int percent))
                {
                    (int? level, BatteryStatus? status) = RecordBatteryLevel(percent);
                    RaiseTelemetryNotifications(level, status, null);
                }
                else
                {
                    await TransitionToStandbyAsync().ConfigureAwait(false);
                }
            }
            catch (TimeoutException)
            {
                await TransitionToStandbyAsync().ConfigureAwait(false);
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

    private void RecordSidetoneLevelPercent(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        lock (_telemetryGate)
        {
            _lastSidetoneLevelPercent = clamped;
        }
    }

    private void ResetTelemetryOnStandbyOrDisconnect()
    {
        lock (_telemetryGate)
        {
            _lastBatteryPercent = -1;
            _lastIsCharging = null;
            _lastSidetoneLevelPercent = -1;
        }

        Interlocked.Exchange(ref _hardwareMicMuted, -1);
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

    private void RaiseTelemetryNotifications(int? batteryLevel, BatteryStatus? batteryStatus, bool? micMute)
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
    }

    private static IReadOnlyList<ushort> BuildCandidateProductIds(ushort? preferredProductId)
    {
        if (!preferredProductId.HasValue)
        {
            return Cloud3WirelessPacketBuilder.ProductIds;
        }

        var list = new List<ushort> { preferredProductId.Value };
        foreach (ushort pid in Cloud3WirelessPacketBuilder.ProductIds)
        {
            if (pid != preferredProductId.Value)
            {
                list.Add(pid);
            }
        }

        return list;
    }
}
