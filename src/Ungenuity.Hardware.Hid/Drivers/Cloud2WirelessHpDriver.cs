using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Hardware.Hid.Drivers;

/// <summary>
/// USB HID wireless driver for the HP HyperX Cloud II Wireless
/// (VID 0x03F0, PID 0x018B, Usage 0xFF90:0x0303, Report ID 0x06, 20-byte interrupt reports).
/// Hardware-verified on firmware BCD 0x4107.
/// </summary>
public sealed class Cloud2WirelessHpDriver
    : WirelessHeadsetDriverBase,
      ISidetoneControl,
      IBatteryMonitor,
      IAutoPowerOffControl,
      IHardwareMicMuteMonitor,
      IBoomMicMonitor
{
    public const string DefaultDisplayName = "HyperX Cloud II Wireless (HP)";
    public const HeadsetCapabilities SupportedCapabilities =
        HeadsetCapabilities.SidetoneToggle |
        HeadsetCapabilities.BatteryStatus |
        HeadsetCapabilities.AutoPowerOff |
        HeadsetCapabilities.HardwareMicMuteEvents |
        HeadsetCapabilities.BoomMicDetection;

    private static readonly TimeSpan DefaultWakeRefreshDelay = TimeSpan.FromMilliseconds(500);

    private readonly IHidInterruptTransport _transport;

    private HidInterruptSession? _session;
    private int? _lastBatteryVoltageMv;
    private Cloud2WirelessHpProtocol.HpChargingState? _lastChargingState;
    private int? _lastAutoPowerOffMinutes;
    private int _sidetoneEnabled = -1;  // -1 = unknown, 0 = off, 1 = on
    private int _hardwareMicMuted = -1; // -1 = unknown, 0 = unmuted, 1 = muted
    private int _boomMicAttached = -1;  // -1 = unknown, 0 = detached, 1 = attached

    public Cloud2WirelessHpDriver(IHidTraceLogger? traceLogger = null)
        : this(
            new HidSharpInterruptTransport(),
            traceLogger,
            DefaultWirelessQueryTimeout,
            DefaultWirelessFallbackPollInterval,
            DefaultWakeRefreshDelay)
    {
    }

    internal Cloud2WirelessHpDriver(
        IHidInterruptTransport transport,
        IHidTraceLogger? traceLogger = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? fallbackPollInterval = null,
        TimeSpan? wakeRefreshDelay = null)
        : base(
            traceLogger,
            queryTimeout,
            fallbackPollInterval,
            wakeRefreshDelay ?? DefaultWakeRefreshDelay)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public override string DisplayName => DefaultDisplayName;

    public override HeadsetCapabilities Capabilities => SupportedCapabilities;

    public override HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud2WirelessHp;

    public override ushort? VendorId => Cloud2WirelessHpProtocol.VendorId;

    public override ushort? ProductId => Cloud2WirelessHpProtocol.ProductId;

    public IReadOnlyList<int> SupportedAutoPowerOffMinutes => IAutoPowerOffControl.DefaultSupportedMinutes;

    public bool? IsHardwareMicMuted => ReadTriState(ref _hardwareMicMuted);

    public bool? IsBoomMicAttached => ReadTriState(ref _boomMicAttached);

    internal int? CachedBatteryVoltageMv
    {
        get
        {
            lock (TelemetryGate)
            {
                return _lastBatteryVoltageMv;
            }
        }
    }

    internal Cloud2WirelessHpProtocol.HpChargingState? CachedChargingState
    {
        get
        {
            lock (TelemetryGate)
            {
                return _lastChargingState;
            }
        }
    }

    internal bool? CachedIsCharging => CachedIsChargingFlag;

    internal int? CachedAutoPowerOffMinutes
    {
        get
        {
            lock (TelemetryGate)
            {
                return _lastAutoPowerOffMinutes;
            }
        }
    }

    internal bool? CachedSidetoneEnabled => ReadTriState(ref _sidetoneEnabled);

    public event EventHandler<int>? BatteryLevelChanged;

    public event EventHandler<BatteryStatus>? BatteryStatusChanged;

    public event EventHandler<bool>? HardwareMicMuteChanged;

    public event EventHandler<bool>? BoomMicAttachedChanged;

    public event EventHandler<bool>? SidetoneEnabledChanged;

    public async Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] reply = await ExecuteQueryAsync(
            session,
            Cloud2WirelessHpProtocol.BuildGetBattery(),
            static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                packet.Span,
                Cloud2WirelessHpProtocol.CommandGetBattery),
            "Cloud2WirelessHp.GetBattery",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud2WirelessHpProtocol.TryParseBatteryReport(reply, out var reading))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Unexpected battery response from HP Cloud II Wireless receiver.");
        }

        (int? levelChange, BatteryStatus? statusChange) = RecordBatteryReading(reading);
        RaiseTelemetryNotifications(new TelemetryDelta(BatteryLevel: levelChange, BatteryStatus: statusChange));
        return reading.Percent;
    }

    public async Task<bool> IsChargingAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] reply = await ExecuteQueryAsync(
            session,
            Cloud2WirelessHpProtocol.BuildGetChargeStatus(),
            static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                packet.Span,
                Cloud2WirelessHpProtocol.CommandChargeStatus),
            "Cloud2WirelessHp.GetChargeStatus",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud2WirelessHpProtocol.TryParseChargeStatus(reply, out var chargingState))
        {
            throw new InvalidOperationException("Unexpected charge status response from HP Cloud II Wireless receiver.");
        }

        BatteryStatus? statusChange = RecordChargingState(chargingState);
        RaiseTelemetryNotifications(new TelemetryDelta(BatteryStatus: statusChange));
        return Cloud2WirelessHpProtocol.IsActivelyCharging(chargingState);
    }

    public async Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] reply = await ExecuteQueryAsync(
            session,
            Cloud2WirelessHpProtocol.BuildGetSidetoneEnabled(),
            static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                packet.Span,
                Cloud2WirelessHpProtocol.CommandGetSidetone),
            "Cloud2WirelessHp.GetSidetone",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(reply, out bool enabled))
        {
            throw new InvalidOperationException("Unexpected sidetone response from HP Cloud II Wireless receiver.");
        }

        bool? changed = RecordTriState(ref _sidetoneEnabled, enabled);
        RaiseTelemetryNotifications(new TelemetryDelta(Sidetone: changed));
        return enabled;
    }

    public async Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] frame = Cloud2WirelessHpProtocol.BuildSetSidetoneEnabled(enabled);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);

        bool? changed = RecordTriState(ref _sidetoneEnabled, enabled);
        RaiseTelemetryNotifications(new TelemetryDelta(Sidetone: changed));
    }

    public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud II Wireless (HP) sidetone is binary ON/OFF only (no hardware gain level).");

    public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("HyperX Cloud II Wireless (HP) sidetone is binary ON/OFF only (no hardware gain level).");

    public async Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        byte[] reply = await ExecuteQueryAsync(
            session,
            Cloud2WirelessHpProtocol.BuildGetAutoPowerOff(),
            static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                packet.Span,
                Cloud2WirelessHpProtocol.CommandGetAutoPowerOff),
            "Cloud2WirelessHp.GetAutoPowerOff",
            cancellationToken).ConfigureAwait(false);

        if (!Cloud2WirelessHpProtocol.TryParseAutoPowerOffMinutes(reply, out int minutes))
        {
            throw new InvalidOperationException("Unexpected auto power-off response from HP Cloud II Wireless receiver.");
        }

        lock (TelemetryGate)
        {
            _lastAutoPowerOffMinutes = minutes;
        }

        return minutes;
    }

    public async Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        HidInterruptSession session = EnsureConnectedSession();
        int clamped = Math.Clamp(minutes, 0, byte.MaxValue);
        byte[] frame = Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(clamped);
        await ExecuteSendAsync(session, frame, cancellationToken).ConfigureAwait(false);

        lock (TelemetryGate)
        {
            _lastAutoPowerOffMinutes = clamped;
        }
    }

    protected override bool HasOpenTransportLocked => _session is not null;

    protected override bool IsTransportOpenAndPresentLocked() =>
        _session is not null &&
        _transport.IsExactInterruptDevicePresent(
            Cloud2WirelessHpProtocol.VendorId,
            Cloud2WirelessHpProtocol.ProductId,
            Cloud2WirelessHpProtocol.TargetUsagePage,
            Cloud2WirelessHpProtocol.TargetUsage,
            Cloud2WirelessHpProtocol.ReportLength,
            Cloud2WirelessHpProtocol.ReportLength,
            Cloud2WirelessHpProtocol.ReportId,
            _session.DevicePath);

    protected override bool TryOpenTransportLocked()
    {
        if (!_transport.TryOpenExactInterruptStream(
                Cloud2WirelessHpProtocol.VendorId,
                Cloud2WirelessHpProtocol.ProductId,
                Cloud2WirelessHpProtocol.TargetUsagePage,
                Cloud2WirelessHpProtocol.TargetUsage,
                Cloud2WirelessHpProtocol.ReportLength,
                Cloud2WirelessHpProtocol.ReportLength,
                Cloud2WirelessHpProtocol.ReportId,
                out IHidInterruptStream? stream))
        {
            LogTraceInfo("Control interface not found or could not be opened.");
            return false;
        }

        var created = new HidInterruptSession(
            stream,
            TraceLogger,
            $"{DisplayName} (0x{Cloud2WirelessHpProtocol.ProductId:X4})");
        created.InputReportReceived += OnSessionInputReportReceived;
        created.StreamFaulted += OnSessionStreamFaulted;
        _session = created;
        LogTraceInfo($"Opened control interface: {created.DevicePath}");
        return true;
    }

    protected override IOException CreateTransportOpenFailedException() =>
        new(
            $"HP HyperX Cloud II Wireless HID receiver (VID 0x{Cloud2WirelessHpProtocol.VendorId:X4}, " +
            $"PID 0x{Cloud2WirelessHpProtocol.ProductId:X4}, " +
            $"Usage 0x{Cloud2WirelessHpProtocol.TargetUsagePage:X4}:0x{Cloud2WirelessHpProtocol.TargetUsage:X4}, " +
            $"ReportLength {Cloud2WirelessHpProtocol.ReportLength}) was not found or could not be opened.");

    protected override async Task CloseTransportCoreAsync()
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

    protected override void SubscribeDeviceWatcher(EventHandler handler) =>
        _transport.DevicesChanged += handler;

    protected override void UnsubscribeDeviceWatcher(EventHandler handler) =>
        _transport.DevicesChanged -= handler;

    protected override async Task<WirelessLinkProbeResult> ProbeWirelessLinkLockedAsync(CancellationToken cancellationToken)
    {
        HidInterruptSession activeSession = _session!;
        try
        {
            byte[] reply = await activeSession.QueryAsync(
                Cloud2WirelessHpProtocol.BuildGetWirelessState(),
                static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                    packet.Span,
                    Cloud2WirelessHpProtocol.CommandWirelessState),
                QueryTimeout,
                cancellationToken,
                "Cloud2WirelessHp.ProbeWirelessState").ConfigureAwait(false);

            bool linked = Cloud2WirelessHpProtocol.TryParseWirelessState(reply, out var state) &&
                          state == Cloud2WirelessHpProtocol.HpWirelessState.Connected;
            return new WirelessLinkProbeResult(linked);
        }
        catch (TimeoutException)
        {
            return new WirelessLinkProbeResult(false);
        }
    }

    protected override async Task<Action?> QueryInitialTelemetryAfterConnectLockedAsync(
        Action? probeNotification,
        CancellationToken cancellationToken)
    {
        TelemetryDelta delta = await QueryInitialTelemetryBestEffortAsync(_session!, cancellationToken)
            .ConfigureAwait(false);

        return () => RaiseTelemetryNotifications(delta);
    }

    protected override async Task RefreshTelemetryAfterHotPlugReconnectAsync(CancellationToken cancellationToken)
    {
        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null)
        {
            return;
        }

        TelemetryDelta delta = await QueryInitialTelemetryBestEffortAsync(session, cancellationToken)
            .ConfigureAwait(false);

        if (!cancellationToken.IsCancellationRequested && !IsDisposed)
        {
            RaiseTelemetryNotifications(delta);
        }
    }

    protected override async Task RefreshTelemetryAfterWakeCoreAsync(CancellationToken cancellationToken)
    {
        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null)
        {
            return;
        }

        TelemetryDelta delta = await QueryInitialTelemetryBestEffortAsync(session, cancellationToken)
            .ConfigureAwait(false);

        if (!cancellationToken.IsCancellationRequested && !IsDisposed)
        {
            RaiseTelemetryNotifications(delta);
        }
    }

    protected override async Task PollTelemetryCoreAsync(CancellationToken cancellationToken)
    {
        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        byte[] batteryReply = await session.QueryAsync(
            Cloud2WirelessHpProtocol.BuildGetBattery(),
            static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                packet.Span,
                Cloud2WirelessHpProtocol.CommandGetBattery),
            QueryTimeout,
            cancellationToken,
            "Cloud2WirelessHp.PollBattery").ConfigureAwait(false);

        if (!Cloud2WirelessHpProtocol.TryParseBatteryReport(batteryReply, out var reading))
        {
            await TransitionToStandbyAsync().ConfigureAwait(false);
            return;
        }

        (int? level, BatteryStatus? status) = RecordBatteryReading(reading);
        RaiseTelemetryNotifications(new TelemetryDelta(BatteryLevel: level, BatteryStatus: status));

        if (cancellationToken.IsCancellationRequested || ConnectionState != HeadsetConnectionState.Connected)
        {
            return;
        }

        try
        {
            byte[] chargeReply = await session.QueryAsync(
                Cloud2WirelessHpProtocol.BuildGetChargeStatus(),
                static packet => Cloud2WirelessHpProtocol.IsReportMatch(
                    packet.Span,
                    Cloud2WirelessHpProtocol.CommandChargeStatus),
                QueryTimeout,
                cancellationToken,
                "Cloud2WirelessHp.PollChargeStatus").ConfigureAwait(false);

            if (Cloud2WirelessHpProtocol.TryParseChargeStatus(chargeReply, out var chargingState))
            {
                BatteryStatus? chargeStatus = RecordChargingState(chargingState);
                RaiseTelemetryNotifications(new TelemetryDelta(BatteryStatus: chargeStatus));
            }
        }
        catch (TimeoutException)
        {
            // Non-fatal charge poll miss.
        }
    }

    protected override void ResetWirelessTelemetryLocked()
    {
        _lastBatteryVoltageMv = null;
        _lastChargingState = null;
        _lastAutoPowerOffMinutes = null;

        Interlocked.Exchange(ref _sidetoneEnabled, -1);
        Interlocked.Exchange(ref _hardwareMicMuted, -1);
        Interlocked.Exchange(ref _boomMicAttached, -1);
    }

    private HidInterruptSession EnsureConnectedSession()
    {
        ThrowIfDisposed();

        HidInterruptSession? session = Volatile.Read(ref _session);
        if (session is null || ConnectionState != HeadsetConnectionState.Connected)
        {
            throw new InvalidOperationException("HP HyperX Cloud II Wireless headset is not connected.");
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
                QueryTimeout,
                cancellationToken,
                operationName).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            if (IsWakeRefreshPending)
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

    private async Task<TelemetryDelta> QueryInitialTelemetryBestEffortAsync(
        HidInterruptSession session,
        CancellationToken cancellationToken)
    {
        TelemetryDelta delta = default;

        // 1. 0x02 Battery Info (voltage mV + percent)
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] batReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetBattery(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandGetBattery),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetBattery").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseBatteryReport(batReply, out var reading))
                {
                    (int? level, BatteryStatus? status) = RecordBatteryReading(reading);
                    delta = delta.Merge(new TelemetryDelta(BatteryLevel: level, BatteryStatus: status));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial battery read.
            }
        }

        // 2. 0x03 Charge Status
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] chgReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetChargeStatus(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandChargeStatus),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetChargeStatus").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseChargeStatus(chgReply, out var chargingState))
                {
                    BatteryStatus? status = RecordChargingState(chargingState);
                    delta = delta.Merge(new TelemetryDelta(BatteryStatus: status));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial charge status read.
            }
        }

        // 3. 0x05 Mic Mute
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] muteReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetMicMute(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandGetMicMute),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetMicMute").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseMicMute(muteReply, out bool muted))
                {
                    delta = delta.Merge(new TelemetryDelta(MicMute: RecordTriState(ref _hardwareMicMuted, muted)));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial mic mute read.
            }
        }

        // 4. 0x06 Sidetone
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] stReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetSidetoneEnabled(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandGetSidetone),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetSidetone").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(stReply, out bool sidetoneOn))
                {
                    delta = delta.Merge(new TelemetryDelta(Sidetone: RecordTriState(ref _sidetoneEnabled, sidetoneOn)));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial sidetone read.
            }
        }

        // 5. 0x07 Auto Power-Off
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] autoOffReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetAutoPowerOff(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandGetAutoPowerOff),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetAutoPowerOff").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseAutoPowerOffMinutes(autoOffReply, out int minutes))
                {
                    lock (TelemetryGate)
                    {
                        _lastAutoPowerOffMinutes = minutes;
                    }
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial auto power-off read.
            }
        }

        // 6. 0x08 Mic Boom Status
        if (!ShouldAbortTelemetrySync(cancellationToken))
        {
            try
            {
                byte[] boomReply = await session.QueryAsync(
                    Cloud2WirelessHpProtocol.BuildGetMicBoomStatus(),
                    static p => Cloud2WirelessHpProtocol.IsReportMatch(
                        p.Span,
                        Cloud2WirelessHpProtocol.CommandMicBoomStatus),
                    QueryTimeout,
                    cancellationToken,
                    "Cloud2WirelessHp.GetMicBoomStatus").ConfigureAwait(false);

                if (Cloud2WirelessHpProtocol.TryParseMicBoomAttached(boomReply, out bool attached))
                {
                    delta = delta.Merge(new TelemetryDelta(BoomMic: RecordTriState(ref _boomMicAttached, attached)));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // Best-effort initial boom mic status read.
            }
        }

        return delta;
    }

    private bool ShouldAbortTelemetrySync(CancellationToken cancellationToken) =>
        IsDisposed || cancellationToken.IsCancellationRequested || ConnectionState != HeadsetConnectionState.Connected;

    private void OnSessionInputReportReceived(object? sender, ReadOnlyMemory<byte> report)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(report.Span, out var parsed))
        {
            return;
        }

        HeadsetConnectionState? stateChangeToRaise = null;
        TelemetryDelta delta = default;
        bool shouldRefreshOnWake = false;

        switch (parsed.Kind)
        {
            case Cloud2WirelessHpProtocol.HpEventKind.WirelessState:
                if (parsed.WirelessState == Cloud2WirelessHpProtocol.HpWirelessState.Connected)
                {
                    stateChangeToRaise = EnsureConnectedFromUnsolicitedEvent(out _);
                    shouldRefreshOnWake = true;
                    LogTraceInfo("Headset powered on / wireless link connected (01 01).");
                }
                else
                {
                    stateChangeToRaise = TransitionToStandbyFromUnsolicitedEvent();
                    LogTraceInfo("Headset powered off / asleep (01 03).");
                }
                break;

            case Cloud2WirelessHpProtocol.HpEventKind.ChargeStatus:
                delta = new TelemetryDelta(BatteryStatus: RecordChargingState(parsed.ChargingState));
                break;

            case Cloud2WirelessHpProtocol.HpEventKind.MicBoom:
                delta = new TelemetryDelta(BoomMic: RecordTriState(ref _boomMicAttached, parsed.BoolValue));
                break;

            case Cloud2WirelessHpProtocol.HpEventKind.MicMute:
                delta = new TelemetryDelta(MicMute: RecordTriState(ref _hardwareMicMuted, parsed.BoolValue));
                break;

            case Cloud2WirelessHpProtocol.HpEventKind.Sidetone:
                delta = new TelemetryDelta(Sidetone: RecordTriState(ref _sidetoneEnabled, parsed.BoolValue));
                break;
        }

        if (shouldRefreshOnWake && !IsDisposed)
        {
            ScheduleWakeTelemetryRefresh();
        }

        RaiseConnectionNotifications(stateChangeToRaise);
        RaiseTelemetryNotifications(delta);
    }

    private (int? Level, BatteryStatus? Status) RecordBatteryReading(
        Cloud2WirelessHpProtocol.HpBatteryReading reading)
    {
        lock (TelemetryGate)
        {
            _lastBatteryVoltageMv = reading.VoltageMv;
            return RecordBatteryLevelLocked(reading.Percent);
        }
    }

    private BatteryStatus? RecordChargingState(Cloud2WirelessHpProtocol.HpChargingState state)
    {
        if (state == Cloud2WirelessHpProtocol.HpChargingState.Error)
        {
            LogTraceInfo("Headset reported charge error (03 03).");
        }

        bool isCharging = Cloud2WirelessHpProtocol.IsActivelyCharging(state);
        lock (TelemetryGate)
        {
            _lastChargingState = state;
            return RecordChargingFlagLocked(isCharging);
        }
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

        if (delta.BoomMic.HasValue)
        {
            BoomMicAttachedChanged?.Invoke(this, delta.BoomMic.Value);
        }

        if (delta.Sidetone.HasValue)
        {
            SidetoneEnabledChanged?.Invoke(this, delta.Sidetone.Value);
        }
    }

    private readonly record struct TelemetryDelta(
        int? BatteryLevel = null,
        BatteryStatus? BatteryStatus = null,
        bool? MicMute = null,
        bool? BoomMic = null,
        bool? Sidetone = null)
    {
        public TelemetryDelta Merge(TelemetryDelta other) => new(
            BatteryLevel: other.BatteryLevel ?? BatteryLevel,
            BatteryStatus: other.BatteryStatus ?? BatteryStatus,
            MicMute: other.MicMute ?? MicMute,
            BoomMic: other.BoomMic ?? BoomMic,
            Sidetone: other.Sidetone ?? Sidetone);
    }
}
