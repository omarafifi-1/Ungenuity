using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID wireless driver for the Kingston HyperX Cloud II Wireless
/// (VID 0x0951, PID 0x1718, Usage 0xFF13:0x0001, 62-byte reports).
/// Supports verified Sidetone ON/OFF (0x19), Auto Shut-Off (0x1A/0x18), Firmware Version (0x11),
/// non-mutating DSP status (0x0A), battery/charging telemetry, and hardware mic mute / 7.1 surround events.
/// </summary>
public sealed class Cloud2WirelessKingstonDriver
    : IHeadsetDriver,
      ISidetoneControl,
      IBatteryMonitor,
      IAutoPowerOffControl,
      IHardwareMicMuteMonitor,
      IHardwareSurroundMonitor
{
    public const string DefaultDisplayName = "HyperX Cloud II Wireless";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle |
        HeadsetCapabilities.BatteryStatus |
        HeadsetCapabilities.AutoPowerOff |
        HeadsetCapabilities.HardwareMicMuteEvents |
        HeadsetCapabilities.HardwareSurroundStatus;

    private const int TransientZeroDebounceCount = 3;

    private static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DefaultFallbackPollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromMilliseconds(500);

    private readonly IKingstonHidTransport _transport;
    private readonly IHidTraceLogger? _traceLogger;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _fallbackPollInterval;
    private readonly TimeSpan _wakeRefreshDelay;
    private readonly TimeSpan _writePacingDelay;
    private readonly TimeSpan _readSliceTimeout;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _telemetryGate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private KingstonHidSession? _session;
    private Timer? _pollTimer;
    private CancellationTokenSource? _wakeRefreshCts;
    private int _connectionState = (int)HeadsetConnectionState.Disconnected;
    private int _lastBatteryPercent = -1;
    private int? _lastBatteryVoltageMv;
    private int _consecutiveTransientZeroCount;
    private Cloud2WirelessKingstonProtocol.KingstonChargingState? _lastChargingState;
    private bool? _lastIsCharging;
    private int? _lastAutoPowerOffMinutes;
    private string? _firmwareVersion;
    private int _sidetoneEnabled = -1;         // -1 = unknown, 0 = off, 1 = on
    private int _hardwareMicMuted = -1;        // -1 = unknown, 0 = unmuted, 1 = muted
    private int _hardwareSurroundEnabled = -1; // -1 = unknown, 0 = stereo, 1 = 7.1 on
    private int _wakeRefreshPending;
    private int _pollInFlight;
    private bool _shouldStayConnected;
    private bool _watcherSubscribed;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private string DeviceLabel => $"{DisplayName} (0x{Cloud2WirelessKingstonProtocol.ProductId:X4})";

    public Cloud2WirelessKingstonDriver(IHidTraceLogger? traceLogger = null)
        : this(
            new PlatformKingstonHidTransport(),
            traceLogger,
            DefaultQueryTimeout,
            DefaultFallbackPollInterval,
            DefaultWakeRefreshDelay,
            KingstonHidSession.DefaultWritePacingDelay,
            KingstonHidSession.DefaultReadSliceTimeout)
    {
    }

    internal Cloud2WirelessKingstonDriver(
        IKingstonHidTransport transport,
        IHidTraceLogger? traceLogger = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? fallbackPollInterval = null,
        TimeSpan? wakeRefreshDelay = null,
        TimeSpan? writePacingDelay = null,
        TimeSpan? readSliceTimeout = null)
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

        _writePacingDelay = writePacingDelay ?? KingstonHidSession.DefaultWritePacingDelay;
        if (_writePacingDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(writePacingDelay));
        }

        _readSliceTimeout = readSliceTimeout ?? KingstonHidSession.DefaultReadSliceTimeout;
        if (_readSliceTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(readSliceTimeout));
        }
    }

    public string DisplayName => DefaultDisplayName;

    public HeadsetCapabilities Capabilities => SupportedCapabilities;

    public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud2WirelessKingston;

    public ushort? VendorId => Cloud2WirelessKingstonProtocol.VendorId;

    public ushort? ProductId => Cloud2WirelessKingstonProtocol.ProductId;

    public string? FirmwareVersion
    {
        get
        {
            lock (_telemetryGate)
            {
                return _firmwareVersion;
            }
        }
    }

    public IReadOnlyList<int> SupportedAutoPowerOffMinutes => IAutoPowerOffControl.DefaultSupportedMinutes;

    public HeadsetConnectionState ConnectionState => (HeadsetConnectionState)Volatile.Read(ref _connectionState);

    public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;

    public bool? IsHardwareMicMuted => ReadTriState(ref _hardwareMicMuted);

    public bool? IsHardwareSurroundEnabled => ReadTriState(ref _hardwareSurroundEnabled);

    internal IHidTraceLogger? TraceLogger => _traceLogger;

    internal int? CachedBatteryVoltageMv
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastBatteryVoltageMv;
            }
        }
    }

    internal Cloud2WirelessKingstonProtocol.KingstonChargingState? CachedChargingState
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastChargingState;
            }
        }
    }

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

    internal int? CachedAutoPowerOffMinutes
    {
        get
        {
            lock (_telemetryGate)
            {
                return _lastAutoPowerOffMinutes;
            }
        }
    }

    public event EventHandler<bool>? ConnectionChanged;

    public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

    public event EventHandler<int>? BatteryLevelChanged;

    public event EventHandler<BatteryStatus>? BatteryStatusChanged;

    public event EventHandler<bool>? HardwareMicMuteChanged;

    public event EventHandler<bool>? HardwareSurroundChanged;

    public event EventHandler<bool>? SidetoneEnabledChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        HeadsetConnectionState? stateChangeToRaise = null;
        TelemetryDelta initialDelta = default;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (_session is null ||
                !_transport.IsDevicePresent(
                    Cloud2WirelessKingstonProtocol.VendorId,
                    Cloud2WirelessKingstonProtocol.ProductId,
                    Cloud2WirelessKingstonProtocol.TargetUsagePage,
                    Cloud2WirelessKingstonProtocol.TargetUsage,
                    Cloud2WirelessKingstonProtocol.ReportLength,
                    Cloud2WirelessKingstonProtocol.ReportLength,
                    Cloud2WirelessKingstonProtocol.ExpectedFeatureReportLength,
                    Cloud2WirelessKingstonProtocol.OutputReportId,
                    _session.DevicePath))
            {
                await CloseSessionLockedAsync().ConfigureAwait(false);

                if (!TryOpenSession(out KingstonHidSession? openedSession))
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                    _traceLogger?.LogInfo(DeviceLabel, "Control interface not found or could not be opened.");
                    throw new IOException(
                        $"Kingston HyperX Cloud II Wireless HID receiver (VID 0x{Cloud2WirelessKingstonProtocol.VendorId:X4}, " +
                        $"PID 0x{Cloud2WirelessKingstonProtocol.ProductId:X4}, " +
                        $"Usage 0x{Cloud2WirelessKingstonProtocol.TargetUsagePage:X4}:0x{Cloud2WirelessKingstonProtocol.TargetUsage:X4}, " +
                        $"ReportLength {Cloud2WirelessKingstonProtocol.ReportLength}) was not found or could not be opened.");
                }

                _session = openedSession;
                _traceLogger?.LogInfo(DeviceLabel, $"Opened control interface: {openedSession.DevicePath}");
            }

            _shouldStayConnected = true;
            EnsureWatcherSubscribedLocked();

            KingstonHidSession activeSession = _session!;
            (bool linked, bool queriedConnectionDuringProbe, TelemetryDelta probeDelta) =
                await ProbeLinkAsync(activeSession, cancellationToken).ConfigureAwait(false);

            initialDelta = initialDelta.Merge(probeDelta);

            if (!linked)
            {
                StopPollTimer();
                ResetTelemetryOnStandbyOrDisconnect();
                stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                _traceLogger?.LogInfo(DeviceLabel, "Transitioned to Standby after initial link probe.");
                return;
            }

            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
            StartPollTimer();
            _traceLogger?.LogInfo(DeviceLabel, "Transitioned to Connected.");

            TelemetryDelta telemetryDelta = await QueryInitialTelemetryBestEffortAsync(
                activeSession,
                includeBattery: false,
                includeConnection: !queriedConnectionDuringProbe,
                cancellationToken).ConfigureAwait(false);
            initialDelta = initialDelta.Merge(telemetryDelta);
        }
        finally
        {
            _lifecycleLock.Release();
            RaiseConnectionNotifications(stateChangeToRaise);
            RaiseTelemetryNotifications(initialDelta);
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
            _traceLogger?.LogInfo(DeviceLabel, "Disconnected.");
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

    public async Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();

        bool? known = ReadTriState(ref _sidetoneEnabled);
        if (known.HasValue)
        {
            return known.Value;
        }

        try
        {
            byte[] dspReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetDspStatus(),
                static packet => Cloud2WirelessKingstonProtocol.IsBitmaskStatusReport(packet.Span),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetDspStatusForSidetone").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseBitmaskStatusReport(dspReply, out var bitmask))
            {
                RaiseTelemetryNotifications(ApplyBitmaskStatus(bitmask));
                return bitmask.SidetoneEnabled;
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException)
        {
            // Non-fatal; return false if unknown.
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }

        return ReadTriState(ref _sidetoneEnabled) ?? false;
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();
        byte[] frame = Cloud2WirelessKingstonProtocol.BuildSetSidetoneEnabled(enabled);

        try
        {
            await session.SendAsync(frame, cancellationToken, "Cloud2WirelessKingston.SetSidetone").ConfigureAwait(false);
        }
        catch (KingstonWriteRejectedException ex)
        {
            throw new InvalidOperationException("Sidetone command was rejected by the receiver (Error 31).", ex);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }

        bool? changed = RecordTriState(ref _sidetoneEnabled, enabled);
        if (changed.HasValue)
        {
            SidetoneEnabledChanged?.Invoke(this, changed.Value);
        }
    }

    public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud II Wireless (Kingston) sidetone is binary ON/OFF only (no hardware gain level).");

    public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud II Wireless (Kingston) sidetone is binary ON/OFF only (no hardware gain level).");

    public async Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();
        byte[] reply;
        try
        {
            reply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetAutoPowerOff(),
                static packet => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    packet.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdGetAutoPowerOff),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetAutoPowerOff").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException)
        {
            int? cached = CachedAutoPowerOffMinutes;
            if (cached.HasValue)
            {
                return cached.Value;
            }

            throw new InvalidOperationException("Auto shut-off query was not answered by the receiver.", ex);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }

        if (!Cloud2WirelessKingstonProtocol.TryParseAutoPowerOffReport(reply, out int minutes))
        {
            throw new InvalidOperationException("Unexpected auto shut-off response from Kingston Cloud II Wireless receiver.");
        }

        lock (_telemetryGate)
        {
            _lastAutoPowerOffMinutes = minutes;
        }

        return minutes;
    }

    public async Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();
        int clamped = Math.Clamp(minutes, 0, byte.MaxValue);
        byte[] frame = Cloud2WirelessKingstonProtocol.BuildSetAutoPowerOff(clamped);

        try
        {
            await session.SendAsync(frame, cancellationToken, "Cloud2WirelessKingston.SetAutoPowerOff").ConfigureAwait(false);
        }
        catch (KingstonWriteRejectedException ex)
        {
            throw new InvalidOperationException("Auto shut-off command was rejected by the receiver (Error 31).", ex);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }

        lock (_telemetryGate)
        {
            _lastAutoPowerOffMinutes = clamped;
        }

        // Follow up with BB 1A GET to verify actual hardware state (non-fatal if Error 31 / timeout).
        try
        {
            byte[] verifyReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetAutoPowerOff(),
                static packet => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    packet.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdGetAutoPowerOff),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.VerifyAutoPowerOff").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseAutoPowerOffReport(verifyReply, out int verifiedMinutes))
            {
                lock (_telemetryGate)
                {
                    _lastAutoPowerOffMinutes = verifiedMinutes;
                }
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException)
        {
            // Keep optimistic clamped value; verification read failure is non-fatal.
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();
        byte[] reply;
        try
        {
            reply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetBattery(),
                static packet => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    packet.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdBattery),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetBattery").ConfigureAwait(false);
        }
        catch (KingstonWriteRejectedException ex)
        {
            int cached = ReadCachedBatteryPercent();
            if (cached >= 0)
            {
                return cached;
            }

            throw new InvalidOperationException("Battery query rejected by receiver.", ex);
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

        if (Cloud2WirelessKingstonProtocol.IsInvalidOrAsleepBatteryReport(reply))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Headset reported 0 mV battery (standby/asleep).");
        }

        if (!Cloud2WirelessKingstonProtocol.TryParseBatteryReport(reply, out var reading))
        {
            throw new InvalidOperationException("Unexpected battery response from Kingston Cloud II Wireless receiver.");
        }

        (int? levelChange, BatteryStatus? statusChange, bool accepted) = RecordBatteryReading(reading);
        RaiseTelemetryNotifications(new TelemetryDelta(BatteryLevel: levelChange, BatteryStatus: statusChange));

        if (!accepted)
        {
            int cached = ReadCachedBatteryPercent();
            if (cached >= 0)
            {
                return cached;
            }

            throw new InvalidOperationException("Suppressed transient 0% battery reading while voltage is healthy.");
        }

        return reading.Percent;
    }

    public async Task<bool> IsChargingAsync(CancellationToken cancellationToken = default)
    {
        KingstonHidSession session = EnsureConnectedSession();
        byte[] reply;
        try
        {
            reply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetCharging(),
                static packet => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    packet.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdCharging),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetCharging").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException)
        {
            bool? cached = CachedIsCharging;
            if (cached.HasValue)
            {
                return cached.Value;
            }

            throw new InvalidOperationException("Charging status query was not answered by receiver.", ex);
        }
        catch (IOException)
        {
            await HandleTransportIoFailureAsync().ConfigureAwait(false);
            throw;
        }

        if (!Cloud2WirelessKingstonProtocol.TryParseChargingReport(reply, out var chargingState))
        {
            throw new InvalidOperationException("Unexpected charging status response from Kingston Cloud II Wireless receiver.");
        }

        BatteryStatus? statusChange = RecordChargingState(chargingState);
        RaiseTelemetryNotifications(new TelemetryDelta(BatteryStatus: statusChange));
        return Cloud2WirelessKingstonProtocol.IsActivelyCharging(chargingState);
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
            _traceLogger?.LogInfo(DeviceLabel, "Disposed.");
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal already completed.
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

    private KingstonHidSession EnsureConnectedSession()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        KingstonHidSession? session = Volatile.Read(ref _session);
        if (session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            throw new InvalidOperationException("Kingston HyperX Cloud II Wireless headset is not connected.");
        }

        return session;
    }

    private async Task<(bool Linked, bool QueriedConnection, TelemetryDelta Delta)> ProbeLinkAsync(
        KingstonHidSession session,
        CancellationToken cancellationToken)
    {
        try
        {
            byte[] batteryReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetBattery(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    p.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdBattery),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.ProbeBattery").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.IsInvalidOrAsleepBatteryReport(batteryReply))
            {
                return (false, false, default);
            }

            if (Cloud2WirelessKingstonProtocol.TryParseBatteryReport(batteryReply, out var reading))
            {
                (int? level, BatteryStatus? status, _) = RecordBatteryReading(reading);
                return (true, false, new TelemetryDelta(BatteryLevel: level, BatteryStatus: status));
            }
        }
        catch (Exception ex) when (ex is TimeoutException or KingstonWriteRejectedException)
        {
            // Fall through to BB 01 connection probe.
        }
        catch (IOException)
        {
            await CloseSessionLockedAsync().ConfigureAwait(false);
            throw;
        }

        try
        {
            byte[] connReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetConnection(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    p.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdConnection),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.ProbeConnection").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseConnectionStatus(connReply, out var status))
            {
                if (status == Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Pairing)
                {
                    _traceLogger?.LogInfo(DeviceLabel, "Receiver reported Pairing mode (BB 01 02).");
                    return (false, true, default);
                }

                return (status == Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Connected, true, default);
            }
        }
        catch (Exception ex) when (ex is TimeoutException or KingstonWriteRejectedException)
        {
            // Non-fatal; treat headset as standby.
        }
        catch (IOException)
        {
            await CloseSessionLockedAsync().ConfigureAwait(false);
            throw;
        }

        return (false, true, default);
    }

    /// <summary>
    /// Strictly non-mutating startup/wake telemetry sequence:
    /// BB 02 (Battery), BB 03 (Charging), BB 01 (Connection), BB 1A (Auto Shut-Off),
    /// BB 11 (Firmware Version), and 06 00 00 00 FF 00 00 68 4A 8E (DSP status -> 0x0A).
    /// NEVER sends BB 19 (SET_SIDE_TONE_ON) or BB 08 (RX-only MUTE_RESPONSE_ID).
    /// </summary>
    private async Task<TelemetryDelta> QueryInitialTelemetryBestEffortAsync(
        KingstonHidSession session,
        bool includeBattery,
        bool includeConnection,
        CancellationToken cancellationToken)
    {
        TelemetryDelta delta = default;

        // 1. BB 02 (Battery + Voltage)
        if (includeBattery)
        {
            try
            {
                byte[] batReply = await session.QueryAsync(
                    Cloud2WirelessKingstonProtocol.BuildGetBattery(),
                    static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                        p.Span,
                        Cloud2WirelessKingstonProtocol.SubcmdBattery),
                    _queryTimeout,
                    cancellationToken,
                    "Cloud2WirelessKingston.GetBattery").ConfigureAwait(false);

                if (Cloud2WirelessKingstonProtocol.TryParseBatteryReport(batReply, out var reading))
                {
                    (int? level, BatteryStatus? status, _) = RecordBatteryReading(reading);
                    delta = delta.Merge(new TelemetryDelta(BatteryLevel: level, BatteryStatus: status));
                }
            }
            catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort battery read.
            }
        }

        // 2. BB 03 (Charging)
        try
        {
            byte[] chgReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetCharging(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    p.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdCharging),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetCharging").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseChargingReport(chgReply, out var chargingState))
            {
                BatteryStatus? status = RecordChargingState(chargingState);
                delta = delta.Merge(new TelemetryDelta(BatteryStatus: status));
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Non-fatal Error 31 / timeout.
        }

        // 3. BB 01 (Connection / Status)
        if (includeConnection)
        {
            try
            {
                byte[] connReply = await session.QueryAsync(
                    Cloud2WirelessKingstonProtocol.BuildGetConnection(),
                    static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                        p.Span,
                        Cloud2WirelessKingstonProtocol.SubcmdConnection),
                    _queryTimeout,
                    cancellationToken,
                    "Cloud2WirelessKingston.GetConnection").ConfigureAwait(false);

                if (Cloud2WirelessKingstonProtocol.TryParseConnectionStatus(connReply, out var connStatus) &&
                    connStatus == Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Pairing)
                {
                    _traceLogger?.LogInfo(DeviceLabel, "Receiver reported Pairing mode (BB 01 02).");
                }
            }
            catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Non-fatal Error 31 / timeout.
            }
        }

        // 4. BB 1A (Auto Shut-Off)
        try
        {
            byte[] autoOffReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetAutoPowerOff(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    p.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdGetAutoPowerOff),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetAutoPowerOff").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseAutoPowerOffReport(autoOffReply, out int minutes))
            {
                lock (_telemetryGate)
                {
                    _lastAutoPowerOffMinutes = minutes;
                }
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Non-fatal Error 31 / timeout.
        }

        // 5. BB 11 (Firmware Version)
        try
        {
            byte[] fwReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetFirmwareVersion(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                    p.Span,
                    Cloud2WirelessKingstonProtocol.SubcmdFirmwareVersion),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetFirmwareVersion").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseFirmwareVersionReport(fwReply, out string version))
            {
                lock (_telemetryGate)
                {
                    _firmwareVersion = version;
                }

                _traceLogger?.LogInfo(DeviceLabel, $"Firmware version: {version}");
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Non-fatal Error 31 / timeout.
        }

        // 6. DSP Status Query (06 00 00 00 FF 00 00 68 4A 8E -> 0x0A bitmask report)
        try
        {
            byte[] dspReply = await session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetDspStatus(),
                static p => Cloud2WirelessKingstonProtocol.IsBitmaskStatusReport(p.Span),
                _queryTimeout,
                cancellationToken,
                "Cloud2WirelessKingston.GetDspStatus").ConfigureAwait(false);

            if (Cloud2WirelessKingstonProtocol.TryParseBitmaskStatusReport(dspReply, out var bitmask))
            {
                delta = delta.Merge(ApplyBitmaskStatus(bitmask));
            }
        }
        catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Non-fatal Error 31 / timeout.
        }

        return delta;
    }

    private void OnSessionInputReportReceived(object? sender, ReadOnlyMemory<byte> report)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!Cloud2WirelessKingstonProtocol.TryParseReport(report.Span, out var parsed))
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        TelemetryDelta delta = default;
        bool shouldRefreshOnWake = false;

        switch (parsed.Kind)
        {
            case Cloud2WirelessKingstonProtocol.KingstonReportKind.Connection:
                switch (parsed.ConnectionStatus)
                {
                    case Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Connected:
                        if (ConnectionState != HeadsetConnectionState.Connected)
                        {
                            stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                            StartPollTimer();
                        }

                        shouldRefreshOnWake = true;
                        break;

                    case Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Pairing:
                        _traceLogger?.LogInfo(DeviceLabel, "Headset receiver reported Pairing mode (BB 01 02).");
                        CancelWakeRefreshSafe();
                        StopPollTimer();
                        ResetTelemetryOnStandbyOrDisconnect();
                        stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                        break;

                    case Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Standby:
                        CancelWakeRefreshSafe();
                        StopPollTimer();
                        ResetTelemetryOnStandbyOrDisconnect();
                        stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Standby);
                        break;
                }
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.Battery:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimer();
                }

                (int? level, BatteryStatus? status, _) = RecordBatteryReading(parsed.Battery);
                delta = new TelemetryDelta(BatteryLevel: level, BatteryStatus: status);
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.Charging:
                if (ConnectionState != HeadsetConnectionState.Connected)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimer();
                    shouldRefreshOnWake = true;
                }

                delta = new TelemetryDelta(BatteryStatus: RecordChargingState(parsed.ChargingState));
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.MicMute:
                delta = new TelemetryDelta(MicMute: RecordTriState(ref _hardwareMicMuted, parsed.BoolValue));
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.Sidetone:
                delta = new TelemetryDelta(Sidetone: RecordTriState(ref _sidetoneEnabled, parsed.BoolValue));
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.AutoPowerOff:
                lock (_telemetryGate)
                {
                    _lastAutoPowerOffMinutes = parsed.IntValue;
                }
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.FirmwareVersion:
                if (!string.IsNullOrEmpty(parsed.FirmwareVersion))
                {
                    lock (_telemetryGate)
                    {
                        _firmwareVersion = parsed.FirmwareVersion;
                    }
                }
                break;

            case Cloud2WirelessKingstonProtocol.KingstonReportKind.BitmaskStatus:
                delta = ApplyBitmaskStatus(parsed.Bitmask);
                break;
        }

        if (shouldRefreshOnWake && !IsDisposed)
        {
            ScheduleWakeTelemetryRefresh();
        }

        RaiseConnectionNotifications(stateChangeToRaise);
        RaiseTelemetryNotifications(delta);
    }

    private TelemetryDelta ApplyBitmaskStatus(Cloud2WirelessKingstonProtocol.KingstonBitmaskStatus bitmask) => new(
        MicMute: RecordTriState(ref _hardwareMicMuted, bitmask.MicMuted),
        Sidetone: RecordTriState(ref _sidetoneEnabled, bitmask.SidetoneEnabled),
        Surround: RecordTriState(ref _hardwareSurroundEnabled, bitmask.Surround71Enabled));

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

        KingstonHidSession? session = Volatile.Read(ref _session);
        if (IsDisposed || cancellationToken.IsCancellationRequested || session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        TelemetryDelta delta = await QueryInitialTelemetryBestEffortAsync(
            session,
            includeBattery: true,
            includeConnection: true,
            cancellationToken).ConfigureAwait(false);

        if (!cancellationToken.IsCancellationRequested && !IsDisposed)
        {
            RaiseTelemetryNotifications(delta);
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
            _traceLogger?.LogInfo(DeviceLabel, "Transport faulted; transitioned to Disconnected.");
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
        KingstonHidSession? connectedSession = null;
        TelemetryDelta initialDelta = default;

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
                bool stillPresent = _transport.IsDevicePresent(
                    Cloud2WirelessKingstonProtocol.VendorId,
                    Cloud2WirelessKingstonProtocol.ProductId,
                    Cloud2WirelessKingstonProtocol.TargetUsagePage,
                    Cloud2WirelessKingstonProtocol.TargetUsage,
                    Cloud2WirelessKingstonProtocol.ReportLength,
                    Cloud2WirelessKingstonProtocol.ReportLength,
                    Cloud2WirelessKingstonProtocol.ExpectedFeatureReportLength,
                    Cloud2WirelessKingstonProtocol.OutputReportId,
                    _session.DevicePath);

                if (!stillPresent)
                {
                    CancelWakeRefreshSafe();
                    StopPollTimer();
                    await CloseSessionLockedAsync().ConfigureAwait(false);
                    ResetTelemetryOnStandbyOrDisconnect();
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Disconnected);
                    _traceLogger?.LogInfo(DeviceLabel, "Device removed; transitioned to Disconnected.");
                }
            }
            else if (TryOpenSession(out KingstonHidSession? reconnectedSession))
            {
                _session = reconnectedSession;
                _traceLogger?.LogInfo(DeviceLabel, $"Device re-attached: {reconnectedSession.DevicePath}");

                (bool linked, bool queriedConnection, TelemetryDelta probeDelta) =
                    await ProbeLinkAsync(reconnectedSession, cancellationToken).ConfigureAwait(false);
                initialDelta = probeDelta;

                if (linked)
                {
                    stateChangeToRaise = UpdateConnectionState(HeadsetConnectionState.Connected);
                    StartPollTimer();
                    shouldRefreshOnConnect = true;
                    connectedSession = reconnectedSession;
                    _ = queriedConnection;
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
            RaiseTelemetryNotifications(initialDelta);
        }

        if (shouldRefreshOnConnect && connectedSession is not null && !IsDisposed)
        {
            TelemetryDelta delta = await QueryInitialTelemetryBestEffortAsync(
                connectedSession,
                includeBattery: false,
                includeConnection: true,
                cancellationToken).ConfigureAwait(false);
            RaiseTelemetryNotifications(delta);
        }
    }

    private bool TryOpenSession([NotNullWhen(true)] out KingstonHidSession? session)
    {
        if (_transport.TryOpenDevice(
                Cloud2WirelessKingstonProtocol.VendorId,
                Cloud2WirelessKingstonProtocol.ProductId,
                Cloud2WirelessKingstonProtocol.TargetUsagePage,
                Cloud2WirelessKingstonProtocol.TargetUsage,
                Cloud2WirelessKingstonProtocol.ReportLength,
                Cloud2WirelessKingstonProtocol.ReportLength,
                Cloud2WirelessKingstonProtocol.ExpectedFeatureReportLength,
                Cloud2WirelessKingstonProtocol.OutputReportId,
                out IKingstonHidDevice? device))
        {
            var created = new KingstonHidSession(
                device,
                _traceLogger,
                DeviceLabel,
                _readSliceTimeout,
                _writePacingDelay);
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
        KingstonHidSession? session = _session;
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

            Timer pollTimer = _pollTimer ??= new Timer(OnFallbackPollTimerTick, null, _fallbackPollInterval, _fallbackPollInterval);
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
                KingstonHidSession? session = Volatile.Read(ref _session);
                if (IsDisposed || session is null || ConnectionState != HeadsetConnectionState.Connected)
                {
                    return;
                }

                byte[] reply = await session.QueryAsync(
                    Cloud2WirelessKingstonProtocol.BuildGetBattery(),
                    static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                        p.Span,
                        Cloud2WirelessKingstonProtocol.SubcmdBattery),
                    _queryTimeout,
                    _disposeCts.Token,
                    "Cloud2WirelessKingston.PollBattery").ConfigureAwait(false);

                if (Cloud2WirelessKingstonProtocol.IsInvalidOrAsleepBatteryReport(reply))
                {
                    await TransitionToStandbyAsync().ConfigureAwait(false);
                    return;
                }

                if (Cloud2WirelessKingstonProtocol.TryParseBatteryReport(reply, out var reading))
                {
                    (int? level, BatteryStatus? status, _) = RecordBatteryReading(reading);
                    RaiseTelemetryNotifications(new TelemetryDelta(BatteryLevel: level, BatteryStatus: status));
                }

                try
                {
                    byte[] chgReply = await session.QueryAsync(
                        Cloud2WirelessKingstonProtocol.BuildGetCharging(),
                        static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(
                            p.Span,
                            Cloud2WirelessKingstonProtocol.SubcmdCharging),
                        _queryTimeout,
                        _disposeCts.Token,
                        "Cloud2WirelessKingston.PollCharging").ConfigureAwait(false);

                    if (Cloud2WirelessKingstonProtocol.TryParseChargingReport(chgReply, out var chargingState))
                    {
                        BatteryStatus? chgStatus = RecordChargingState(chargingState);
                        RaiseTelemetryNotifications(new TelemetryDelta(BatteryStatus: chgStatus));
                    }
                }
                catch (Exception ex) when (ex is KingstonWriteRejectedException or TimeoutException)
                {
                    // Non-fatal charging poll miss.
                }
            }
            catch (KingstonWriteRejectedException)
            {
                // Non-fatal Error 31; keep connection alive.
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

    private (int? Level, BatteryStatus? Status, bool Accepted) RecordBatteryReading(
        Cloud2WirelessKingstonProtocol.KingstonBatteryReading reading)
    {
        if (reading.VoltageMv <= 0 || reading.Percent < 0 || reading.Percent > 100)
        {
            return (null, null, false);
        }

        lock (_telemetryGate)
        {
            _lastBatteryVoltageMv = reading.VoltageMv;

            if (Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(reading))
            {
                _consecutiveTransientZeroCount++;
                if (_consecutiveTransientZeroCount < TransientZeroDebounceCount)
                {
                    _traceLogger?.LogInfo(
                        DeviceLabel,
                        $"Debounced transient 0% battery reading ({reading.VoltageMv} mV, count {_consecutiveTransientZeroCount}/{TransientZeroDebounceCount}).");
                    return (null, null, false);
                }
            }
            else
            {
                _consecutiveTransientZeroCount = 0;
            }

            int clamped = Math.Clamp(reading.Percent, 0, 100);
            bool changed = _lastBatteryPercent != clamped;
            _lastBatteryPercent = clamped;
            if (!changed)
            {
                return (null, null, true);
            }

            return (clamped, new BatteryStatus(clamped, _lastIsCharging ?? false), true);
        }
    }

    private BatteryStatus? RecordChargingState(Cloud2WirelessKingstonProtocol.KingstonChargingState state)
    {
        bool isCharging = Cloud2WirelessKingstonProtocol.IsActivelyCharging(state);
        lock (_telemetryGate)
        {
            _lastChargingState = state;
            bool changed = !_lastIsCharging.HasValue || _lastIsCharging.Value != isCharging;
            _lastIsCharging = isCharging;
            if (!changed || _lastBatteryPercent < 0)
            {
                return null;
            }

            return new BatteryStatus(_lastBatteryPercent, isCharging);
        }
    }

    private int ReadCachedBatteryPercent()
    {
        lock (_telemetryGate)
        {
            return _lastBatteryPercent;
        }
    }

    private static bool? ReadTriState(ref int field) => Volatile.Read(ref field) switch
    {
        1 => true,
        0 => false,
        _ => null,
    };

    private static bool? RecordTriState(ref int field, bool value)
    {
        int next = value ? 1 : 0;
        int prev = Interlocked.Exchange(ref field, next);
        return prev != next ? value : null;
    }

    private void ResetTelemetryOnStandbyOrDisconnect()
    {
        lock (_telemetryGate)
        {
            _lastBatteryPercent = -1;
            _lastBatteryVoltageMv = null;
            _consecutiveTransientZeroCount = 0;
            _lastChargingState = null;
            _lastIsCharging = null;
            _lastAutoPowerOffMinutes = null;
            _firmwareVersion = null;
        }

        Interlocked.Exchange(ref _sidetoneEnabled, -1);
        Interlocked.Exchange(ref _hardwareMicMuted, -1);
        Interlocked.Exchange(ref _hardwareSurroundEnabled, -1);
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

    private void RaiseTelemetryNotifications(TelemetryDelta delta)
    {
        if (delta.BatteryLevel.HasValue)
        {
            BatteryLevelChanged?.Invoke(this, delta.BatteryLevel.Value);
        }

        if (delta.BatteryStatus is not null)
        {
            BatteryStatusChanged?.Invoke(this, delta.BatteryStatus);
        }

        if (delta.MicMute.HasValue)
        {
            HardwareMicMuteChanged?.Invoke(this, delta.MicMute.Value);
        }

        if (delta.Sidetone.HasValue)
        {
            SidetoneEnabledChanged?.Invoke(this, delta.Sidetone.Value);
        }

        if (delta.Surround.HasValue)
        {
            HardwareSurroundChanged?.Invoke(this, delta.Surround.Value);
        }
    }

    private readonly record struct TelemetryDelta(
        int? BatteryLevel = null,
        BatteryStatus? BatteryStatus = null,
        bool? MicMute = null,
        bool? Sidetone = null,
        bool? Surround = null)
    {
        public TelemetryDelta Merge(TelemetryDelta other) => new(
            BatteryLevel: other.BatteryLevel ?? BatteryLevel,
            BatteryStatus: other.BatteryStatus ?? BatteryStatus,
            MicMute: other.MicMute ?? MicMute,
            Sidetone: other.Sidetone ?? Sidetone,
            Surround: other.Surround ?? Surround);
    }
}
