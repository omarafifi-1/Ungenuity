using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID wireless driver for HyperX Cloud III S Wireless (VID 0x03F0, PID 0x06BE / 0x02CC, Usage 0x01C0:0x0001).
/// Protocol attribution (MIT / Public Domain): cloud3s-web-control (PROTOCOL.md / hyperx_cloud3s.py),
/// HaloBattery, HyperHeadset (cloud_iii_s_wireless.rs), and HeadsetControl #486.
/// </summary>
public sealed class Cloud3SWirelessDriver
    : IHeadsetDriver,
      ISidetoneControl,
      IBatteryMonitor,
      IAutoPowerOffControl,
      IVoicePromptControl,
      IHardwareMicMuteMonitor,
      IHardwareEqControl
{
    public const string DefaultDisplayName = "HyperX Cloud III S Wireless";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle |
        HeadsetCapabilities.SidetoneLevel |
        HeadsetCapabilities.BatteryStatus |
        HeadsetCapabilities.AutoPowerOff |
        HeadsetCapabilities.VoicePrompts |
        HeadsetCapabilities.HardwareEq |
        HeadsetCapabilities.HardwareMicMuteEvents;

    private static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DefaultInterWriteDelay = TimeSpan.FromMilliseconds(Cloud3SWirelessPacketBuilder.DefaultInterWriteDelayMs);
    private static readonly TimeSpan DefaultFallbackPollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromMilliseconds(400);

    private readonly IHidInterruptTransport _transport;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly IReadOnlyList<ushort> _candidateProductIds;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _interWriteDelay;
    private readonly TimeSpan _fallbackPollInterval;
    private readonly TimeSpan _wakeRefreshDelay;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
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
    private int _hardwareMicMuted = -1;
    private bool? _hardwareEqEnabled;
    private int _pollInFlight;
    private bool _shouldStayConnected;
    private bool _watcherSubscribed;
    private bool _disposed;

    public Cloud3SWirelessDriver(ushort? preferredProductId = null, IHidTraceLogger? traceLogger = null)
        : this(
            new HidSharpInterruptTransport(),
            preferredProductId,
            traceLogger,
            DefaultQueryTimeout,
            DefaultInterWriteDelay,
            DefaultFallbackPollInterval,
            DefaultWakeRefreshDelay)
    {
    }

    internal Cloud3SWirelessDriver(
        IHidInterruptTransport transport,
        ushort? preferredProductId = null,
        IHidTraceLogger? traceLogger = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? interWriteDelay = null,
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

        _interWriteDelay = interWriteDelay ?? DefaultInterWriteDelay;
        if (_interWriteDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interWriteDelay));
        }

        _fallbackPollInterval = fallbackPollInterval ?? DefaultFallbackPollInterval;
        _wakeRefreshDelay = wakeRefreshDelay ?? DefaultWakeRefreshDelay;
        if (_wakeRefreshDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(wakeRefreshDelay));
        }

        _candidateProductIds = BuildCandidateProductIds(preferredProductId);
    }

    public string DisplayName => DefaultDisplayName;

    public HeadsetCapabilities Capabilities => SupportedCapabilities;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3SWireless;

    public ushort? VendorId => Cloud3SWirelessPacketBuilder.VendorId;

    public ushort? ProductId => _activeProductId ?? _candidateProductIds[0];

    public SidetoneGainRange SidetoneGainRange => SidetoneGainRange.Symmetric6Db;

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
                    Cloud3SWirelessPacketBuilder.VendorId,
                    _activeProductId.Value,
                    Cloud3SWirelessPacketBuilder.TargetUsagePage,
                    Cloud3SWirelessPacketBuilder.TargetUsage,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.CommandReportId,
                    _session.DevicePath))
            {
                await CloseSessionLockedAsync().ConfigureAwait(false);

                if (!TryOpenSession(out HidInterruptSession? openedSession, out ushort openedPid))
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                    throw new IOException(
                        $"HyperX Cloud III S Wireless HID receiver (VID 0x{Cloud3SWirelessPacketBuilder.VendorId:X4}, " +
                        $"Usage 0x{Cloud3SWirelessPacketBuilder.TargetUsagePage:X4}:0x{Cloud3SWirelessPacketBuilder.TargetUsage:X4}) " +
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
                byte[] linkRequest = Cloud3SWirelessPacketBuilder.BuildGetLinkStatus(activeSession.MaxOutputReportLength);
                byte[] linkReply = await activeSession.QueryAsync(
                    linkRequest,
                    packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                        packet.Span,
                        Cloud3SWirelessPacketBuilder.CommandGetLink),
                    _queryTimeout,
                    cancellationToken,
                    operationName: "Cloud3SWireless.GetLinkStatus").ConfigureAwait(false);

                linked = Cloud3SWirelessPacketBuilder.TryParseLinkStatus(
                    linkReply,
                    out bool isConnected,
                    out _) && isConnected;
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
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetBattery),
            "Cloud3SWireless.GetBattery",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseBatteryPercent(reply, out int percent))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (invalid or 0xFF battery reading).");
        }

        (int? levelChange, BatteryStatus? statusChange) = RecordBatteryLevel(percent);
        RaiseTelemetryNotifications(levelChange, statusChange, null);
        return percent;
    }

    public async Task<bool> IsChargingAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetCharging(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetCharging),
            "Cloud3SWireless.GetCharging",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseChargingStatus(reply, out bool isCharging, out _))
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
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetSidetoneEnabled(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetSidetone),
            "Cloud3SWireless.GetSidetoneEnabled",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseSidetoneEnabled(reply, out bool enabled))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (sidetone state unavailable).");
        }

        return enabled;
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud3SWirelessPacketBuilder.BuildSetSidetoneEnabled(enabled, session.MaxOutputReportLength);
        await SendWithPacingAsync(session, [frame], cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetSidetoneLevel(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel),
            "Cloud3SWireless.GetSidetoneLevel",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(reply, out sbyte levelDb, out _))
        {
            throw new InvalidOperationException("Unexpected sidetone level response from Cloud III S Wireless receiver.");
        }

        int percent = Cloud3SWirelessPacketBuilder.SidetoneLevelDbToPercent(levelDb);
        RecordSidetoneLevelPercent(percent);
        return percent;
    }

    public async Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        int clampedPercent = Math.Clamp(level, 0, 100);
        sbyte levelDb = Cloud3SWirelessPacketBuilder.PercentToSidetoneLevelDb(clampedPercent);
        byte[] frame = Cloud3SWirelessPacketBuilder.BuildSetSidetoneLevelDb(levelDb, session.MaxOutputReportLength);
        await SendWithPacingAsync(session, [frame], cancellationToken).ConfigureAwait(false);
        RecordSidetoneLevelPercent(Cloud3SWirelessPacketBuilder.SidetoneLevelDbToPercent(levelDb));
    }

    public async Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetAutoPowerOff(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetAutoPowerOff),
            "Cloud3SWireless.GetAutoPowerOff",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseAutoPowerOffMinutes(reply, out int minutes))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (auto power-off reading unavailable).");
        }

        return minutes;
    }

    public async Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud3SWirelessPacketBuilder.BuildSetAutoPowerOff(minutes, session.MaxOutputReportLength);
        await SendWithPacingAsync(session, [frame], cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> GetVoicePromptsEnabledAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] request = Cloud3SWirelessPacketBuilder.BuildGetVoicePrompts(session.MaxOutputReportLength);
        byte[] reply = await ExecuteQueryAsync(
            session,
            request,
            packet => Cloud3SWirelessPacketBuilder.IsCommandReply(
                packet.Span,
                Cloud3SWirelessPacketBuilder.CommandGetVoicePrompts),
            "Cloud3SWireless.GetVoicePrompts",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud3SWirelessPacketBuilder.TryParseVoicePromptsEnabled(reply, out bool enabled))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset is in standby (voice prompts state unavailable).");
        }

        return enabled;
    }

    public async Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud3SWirelessPacketBuilder.BuildSetVoicePrompts(enabled, session.MaxOutputReportLength);
        await SendWithPacingAsync(session, [frame], cancellationToken).ConfigureAwait(false);
    }

    public Task<bool?> GetHardwareEqEnabledAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_telemetryGate)
        {
            return Task.FromResult(_hardwareEqEnabled);
        }
    }

    public async Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();

        if (!enabled)
        {
            IReadOnlyList<byte[]> flatPackets = Cloud3SWirelessPacketBuilder.BuildFlatEqPackets(session.MaxOutputReportLength);
            await SendWithPacingAsync(session, flatPackets, cancellationToken).ConfigureAwait(false);
        }

        lock (_telemetryGate)
        {
            _hardwareEqEnabled = enabled;
        }
    }

    public async Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);
        HidInterruptSession session = EnsureConnectedSession();

        IReadOnlyList<byte[]> packets = Cloud3SWirelessPacketBuilder.BuildSetEqProfile(
            eqProfile,
            session.MaxOutputReportLength);
        await SendWithPacingAsync(session, packets, cancellationToken).ConfigureAwait(false);

        lock (_telemetryGate)
        {
            _hardwareEqEnabled = true;
        }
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
            _writeLock.Dispose();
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
            throw new InvalidOperationException("HyperX Cloud III S Wireless headset is not connected.");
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

    private async Task SendWithPacingAsync(
        HidInterruptSession session,
        IReadOnlyList<byte[]> frames,
        CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int i = 0; i < frames.Count; i++)
            {
                await session.SendAsync(frames[i], cancellationToken).ConfigureAwait(false);
                if (_interWriteDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_interWriteDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _writeLock.Release();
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

        if (!Cloud3SWirelessPacketBuilder.TryParseNotification(report.Span, out var notification))
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        int? batteryLevelToRaise = null;
        BatteryStatus? batteryStatusToRaise = null;
        bool? micMuteToRaise = null;
        bool wokeFromStandby = false;

        switch (notification.Kind)
        {
            case Cloud3SWirelessPacketBuilder.Cloud3SEventKind.HeadsetLink:
                if (notification.BoolValue)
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

            case Cloud3SWirelessPacketBuilder.Cloud3SEventKind.Battery:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimerSafe();
                    wokeFromStandby = true;
                }

                (batteryLevelToRaise, batteryStatusToRaise) = RecordBatteryLevel(notification.IntValue);
                break;

            case Cloud3SWirelessPacketBuilder.Cloud3SEventKind.Charging:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimerSafe();
                    wokeFromStandby = true;
                }

                batteryStatusToRaise = RecordChargingState(notification.BoolValue);
                break;

            case Cloud3SWirelessPacketBuilder.Cloud3SEventKind.MicMute:
                micMuteToRaise = RecordMicMuteState(notification.BoolValue);
                break;

            case Cloud3SWirelessPacketBuilder.Cloud3SEventKind.Sidetone:
                // Sidetone toggle notifications are recognized safely without disrupting queries.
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
                Cloud3SWirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength),
                p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetBattery),
                _queryTimeout,
                cancellationToken,
                "Cloud3SWireless.GetBattery").ConfigureAwait(false);

            if (Cloud3SWirelessPacketBuilder.TryParseBatteryPercent(batReply, out int percent))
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
                Cloud3SWirelessPacketBuilder.BuildGetCharging(session.MaxOutputReportLength),
                p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetCharging),
                _queryTimeout,
                cancellationToken,
                "Cloud3SWireless.GetCharging").ConfigureAwait(false);

            if (Cloud3SWirelessPacketBuilder.TryParseChargingStatus(chgReply, out bool isCharging, out _))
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
                Cloud3SWirelessPacketBuilder.BuildGetMicMute(session.MaxOutputReportLength),
                p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetMicMute),
                _queryTimeout,
                cancellationToken,
                "Cloud3SWireless.GetMicMute").ConfigureAwait(false);

            if (Cloud3SWirelessPacketBuilder.TryParseMicMute(muteReply, out bool muted))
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
            byte[] sidetoneLevelReply = await session.QueryAsync(
                Cloud3SWirelessPacketBuilder.BuildGetSidetoneLevel(session.MaxOutputReportLength),
                p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel),
                _queryTimeout,
                cancellationToken,
                "Cloud3SWireless.GetSidetoneLevel").ConfigureAwait(false);

            if (Cloud3SWirelessPacketBuilder.TryParseSidetoneLevelSignedByte(sidetoneLevelReply, out sbyte levelDb, out _))
            {
                RecordSidetoneLevelPercent(Cloud3SWirelessPacketBuilder.SidetoneLevelDbToPercent(levelDb));
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Best-effort initial sidetone level read; older firmware may not reply.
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
                    Cloud3SWirelessPacketBuilder.VendorId,
                    _activeProductId.Value,
                    Cloud3SWirelessPacketBuilder.TargetUsagePage,
                    Cloud3SWirelessPacketBuilder.TargetUsage,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.CommandReportId,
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
                        Cloud3SWirelessPacketBuilder.BuildGetLinkStatus(reconnectedSession.MaxOutputReportLength),
                        p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetLink),
                        _queryTimeout,
                        cancellationToken,
                        "Cloud3SWireless.GetLinkStatus").ConfigureAwait(false);

                    linked = Cloud3SWirelessPacketBuilder.TryParseLinkStatus(reply, out bool isConnected, out _) && isConnected;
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
                    Cloud3SWirelessPacketBuilder.VendorId,
                    pid,
                    Cloud3SWirelessPacketBuilder.TargetUsagePage,
                    Cloud3SWirelessPacketBuilder.TargetUsage,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.MinFrameLength,
                    Cloud3SWirelessPacketBuilder.CommandReportId,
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
                    Cloud3SWirelessPacketBuilder.BuildGetBattery(session.MaxOutputReportLength),
                    p => Cloud3SWirelessPacketBuilder.IsCommandReply(p.Span, Cloud3SWirelessPacketBuilder.CommandGetBattery),
                    _queryTimeout,
                    _disposeCts.Token,
                    "Cloud3SWireless.PollBattery").ConfigureAwait(false);

                if (Cloud3SWirelessPacketBuilder.TryParseBatteryPercent(reply, out int percent))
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
            return Cloud3SWirelessPacketBuilder.ProductIds;
        }

        var list = new List<ushort> { preferredProductId.Value };
        foreach (ushort pid in Cloud3SWirelessPacketBuilder.ProductIds)
        {
            if (pid != preferredProductId.Value)
            {
                list.Add(pid);
            }
        }

        return list;
    }
}
