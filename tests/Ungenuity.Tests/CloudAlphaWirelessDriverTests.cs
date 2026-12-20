using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using Ungenuity.Hardware.Hid.Transport;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class CloudAlphaWirelessDriverTests
{
    private const string CapturedGetConnConnectedHex = "21 BB 03 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedGetMicUnmutedHex = "21 BB 05 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedGetSleep30Hex = "21 BB 07 1E 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedGetVoicePromptsOnHex = "21 BB 09 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedGetBattery44Hex = "21 BB 0B 2C 0E F4 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedGetChargingOffHex = "21 BB 0C 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";

    private const string CapturedEventMicMuteOnHex = "21 BB 23 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventMicMuteOffHex = "21 BB 23 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventBoomMicDetachedHex = "21 BB 20 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventBoomMicAttachedHex = "21 BB 20 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventChargingOnHex = "21 BB 26 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventChargingOffHex = "21 BB 26 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventPowerOffHex = "21 BB 24 01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string CapturedEventPowerOnHex = "21 BB 24 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";

    [Fact]
    public void ProtocolBuilders_ProduceExact31ByteFramesWithReportIdAndHeader()
    {
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetConnection(), 0x03, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetMicMute(), 0x05, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetSleepTimer(), 0x07, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetVoicePrompts(), 0x09, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetBattery(), 0x0B, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildGetCharging(), 0x0C, 0x00);

        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSidetoneEnabled(false), 0x10, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSidetoneEnabled(true), 0x10, 0x01);

        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(10), 0x12, 0x0A);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(20), 0x12, 0x14);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(30), 0x12, 0x1E);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(0), 0x12, 0x1E);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(12), 0x12, 0x0A);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(22), 0x12, 0x14);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetSleepTimer(60), 0x12, 0x1E);

        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetVoicePrompts(false), 0x13, 0x00);
        AssertFramePrefix(CloudAlphaWirelessProtocol.BuildSetVoicePrompts(true), 0x13, 0x01);
    }

    [Fact]
    public void ProtocolParsers_ParseExactCapturedDumpFramesAndRejectInvalidValues()
    {
        // 0x03 connection
        Assert.True(CloudAlphaWirelessProtocol.TryParseConnectionState(ParseHex(CapturedGetConnConnectedHex), out bool conn));
        Assert.True(conn);
        Assert.True(CloudAlphaWirelessProtocol.TryParseConnectionState(MakeFrame(0x03, 0x01), out conn));
        Assert.False(conn);
        Assert.False(CloudAlphaWirelessProtocol.TryParseConnectionState(MakeFrame(0x03, 0x00), out _));

        // 0x05 mic mute — must NEVER be interpreted as boom mic presence
        byte[] mic05Unmuted = ParseHex(CapturedGetMicUnmutedHex);
        byte[] mic05Muted = MakeFrame(0x05, 0x01);
        Assert.True(CloudAlphaWirelessProtocol.TryParseMicMute(mic05Unmuted, out bool muted));
        Assert.False(muted);
        Assert.True(CloudAlphaWirelessProtocol.TryParseMicMute(mic05Muted, out muted));
        Assert.True(muted);
        Assert.False(CloudAlphaWirelessProtocol.TryParseBoomMicAttached(mic05Unmuted, out _));
        Assert.False(CloudAlphaWirelessProtocol.TryParseBoomMicAttached(mic05Muted, out _));
        Assert.False(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(mic05Unmuted, out _));
        Assert.False(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(mic05Muted, out _));

        // 0x07 sleep timer
        Assert.True(CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(ParseHex(CapturedGetSleep30Hex), out int mins));
        Assert.Equal(30, mins);
        Assert.True(CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(MakeFrame(0x07, 0x0A), out mins));
        Assert.Equal(10, mins);
        Assert.True(CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(MakeFrame(0x07, 0x14), out mins));
        Assert.Equal(20, mins);
        Assert.False(CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(MakeFrame(0x07, 0x00), out _));
        Assert.False(CloudAlphaWirelessProtocol.TryParseSleepTimerMinutes(MakeFrame(0x07, 0x0F), out _));

        // 0x09 voice prompts
        Assert.True(CloudAlphaWirelessProtocol.TryParseVoicePromptsEnabled(ParseHex(CapturedGetVoicePromptsOnHex), out bool prompts));
        Assert.True(prompts);
        Assert.True(CloudAlphaWirelessProtocol.TryParseVoicePromptsEnabled(MakeFrame(0x09, 0x00), out prompts));
        Assert.False(prompts);

        // 0x0B battery — MUST allow non-zero trailing bytes in bytes[4..30]
        byte[] battery44 = ParseHex(CapturedGetBattery44Hex);
        Assert.True(CloudAlphaWirelessProtocol.TryParseBatteryPercent(battery44, out int pct));
        Assert.Equal(44, pct);
        Assert.False(CloudAlphaWirelessProtocol.TryParseBatteryPercent(MakeFrame(0x0B, 101), out _));

        // 0x0C charging
        Assert.True(CloudAlphaWirelessProtocol.TryParseChargingState(ParseHex(CapturedGetChargingOffHex), out bool charging));
        Assert.False(charging);
        Assert.True(CloudAlphaWirelessProtocol.TryParseChargingState(MakeFrame(0x0C, 0x01), out charging));
        Assert.True(charging);

        // Unsolicited events: 0x23, 0x20, 0x26, 0x24, 0x22
        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventMicMuteOnHex), out var evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.MicMute, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventMicMuteOffHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.MicMute, evt.Kind);
        Assert.False(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventBoomMicDetachedHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.BoomMic, evt.Kind);
        Assert.False(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventBoomMicAttachedHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.BoomMic, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventChargingOnHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.Charging, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventChargingOffHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.Charging, evt.Kind);
        Assert.False(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventPowerOffHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.PowerState, evt.Kind);
        Assert.False(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(ParseHex(CapturedEventPowerOnHex), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.PowerState, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(MakeFrame(0x22, 0x01), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.Sidetone, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(CloudAlphaWirelessProtocol.TryParseUnsolicitedEvent(MakeFrame(0x22, 0x00), out evt));
        Assert.Equal(CloudAlphaWirelessProtocol.AlphaEventKind.Sidetone, evt.Kind);
        Assert.False(evt.BoolValue);
    }

    [Fact]
    public void DriverRegistry_RegistersCloudAlphaWirelessAndMetadataMatchesSpec()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();
        Assert.True(registry.IsSupported(CloudAlphaWirelessProtocol.VendorId, CloudAlphaWirelessProtocol.ProductId));
        Assert.True(registry.TryCreateDriver(0x03F0, 0x098D, out var created));

        var driver = Assert.IsType<CloudAlphaWirelessDriver>(created);
        Assert.Equal(CloudAlphaWirelessDriver.DefaultDisplayName, driver.DisplayName);
        Assert.Equal(HeadsetAudioTarget.CloudAlphaWireless, driver.AudioTarget);
        Assert.Equal((ushort)0x03F0, driver.VendorId);
        Assert.Equal((ushort)0x098D, driver.ProductId);
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneToggle));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareEq));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.BatteryStatus));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.AutoPowerOff));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.VoicePrompts));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareMicMuteEvents));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.BoomMicDetection));
        Assert.Equal([10, 20, 30], driver.SupportedAutoPowerOffMinutes);
    }

    [Fact]
    public async Task ConnectAsync_RejectsCol02AndNon31ByteInterfaces()
    {
        var col02Transport = new FakeInterruptTransport
        {
            CurrentStream = new FakeInterruptStream(maxIn: 2, maxOut: 0),
            IsPresent = true,
        };
        await using var col02Driver = new CloudAlphaWirelessDriver(
            col02Transport,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);
        await Assert.ThrowsAsync<IOException>(() => col02Driver.ConnectAsync());
        Assert.Equal(HeadsetConnectionState.Disconnected, col02Driver.ConnectionState);

        var wrongLengthTransport = new FakeInterruptTransport
        {
            CurrentStream = new FakeInterruptStream(maxIn: 64, maxOut: 64),
            IsPresent = true,
        };
        await using var wrongLengthDriver = new CloudAlphaWirelessDriver(
            wrongLengthTransport,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);
        await Assert.ThrowsAsync<IOException>(() => wrongLengthDriver.ConnectAsync());
        Assert.Equal(HeadsetConnectionState.Disconnected, wrongLengthDriver.ConnectionState);
    }

    [Fact]
    public async Task Driver_QueriesInitialState_LogsRaw0x0B_HandlesUnsolicitedEventsAndSidetone()
    {
        var traceLogger = new RecordingTraceLogger();
        var stream = CreateAlphaStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new CloudAlphaWirelessDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(80));

        BatteryStatus? lastBatteryStatus = null;
        driver.BatteryStatusChanged += (_, status) => lastBatteryStatus = status;

        bool? lastBoomMic = null;
        driver.BoomMicAttachedChanged += (_, attached) => lastBoomMic = attached;

        bool? lastSidetoneEvent = null;
        driver.SidetoneEnabledChanged += (_, enabled) => lastSidetoneEvent = enabled;

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Null(driver.IsBoomMicAttached); // Default unknown/connected until 0x20 arrives
        Assert.False(driver.IsHardwareMicMuted);
        Assert.Equal(30, driver.CachedSleepTimerMinutes);
        Assert.True(driver.CachedVoicePromptsEnabled);
        Assert.Equal(false, driver.CachedIsCharging);
        Assert.NotNull(lastBatteryStatus);
        Assert.Equal(44, lastBatteryStatus.Percent);
        Assert.False(lastBatteryStatus.IsCharging);
        Assert.Contains(traceLogger.InfoMessages, m => m.Contains("0B", StringComparison.OrdinalIgnoreCase) && m.Contains("2C 0E F4 01", StringComparison.OrdinalIgnoreCase));

        // Verify all 6 initial GET opcodes were issued
        Assert.Contains(stream.SentReports, r => r[2] == 0x03);
        Assert.Contains(stream.SentReports, r => r[2] == 0x0B);
        Assert.Contains(stream.SentReports, r => r[2] == 0x0C);
        Assert.Contains(stream.SentReports, r => r[2] == 0x05);
        Assert.Contains(stream.SentReports, r => r[2] == 0x07);
        Assert.Contains(stream.SentReports, r => r[2] == 0x09);

        // Toggle-only sidetone: SET 0x10 updates local state without requiring 0x22 echo
        await driver.SetSidetoneEnabledAsync(true);
        Assert.True(await driver.GetSidetoneEnabledAsync());
        Assert.True(lastSidetoneEvent);
        Assert.Contains(stream.SentReports, r => r[0] == 0x21 && r[1] == 0xBB && r[2] == 0x10 && r[3] == 0x01);

        // Gain level APIs must throw NotSupportedException
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.GetSidetoneLevelAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.SetSidetoneLevelAsync(50));

        // Unsolicited 0x22 turns sidetone off
        stream.EnqueueInputReport(MakeFrame(0x22, 0x00));
        await WaitUntilAsync(() => lastSidetoneEvent == false);
        Assert.False(await driver.GetSidetoneEnabledAsync());

        // Unsolicited 0x20 detaches and reattaches boom mic
        stream.EnqueueInputReport(ParseHex(CapturedEventBoomMicDetachedHex));
        await WaitUntilAsync(() => driver.IsBoomMicAttached == false && lastBoomMic == false);
        stream.EnqueueInputReport(ParseHex(CapturedEventBoomMicAttachedHex));
        await WaitUntilAsync(() => driver.IsBoomMicAttached == true && lastBoomMic == true);

        // Unsolicited 0x26 updates live charging state
        stream.EnqueueInputReport(ParseHex(CapturedEventChargingOnHex));
        await WaitUntilAsync(() => driver.CachedIsCharging == true && lastBatteryStatus?.IsCharging == true);
        stream.EnqueueInputReport(ParseHex(CapturedEventChargingOffHex));
        await WaitUntilAsync(() => driver.CachedIsCharging == false && lastBatteryStatus?.IsCharging == false);

        // Clean stream disposal on disconnect
        await driver.DisconnectAsync();
        Assert.Equal(HeadsetConnectionState.Disconnected, driver.ConnectionState);
        Assert.Null(driver.CachedIsCharging);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task PowerOffThenPowerOn_ResetsChargingRefreshesAfterSettleDelayAndReappliesSidetone()
    {
        var stream = CreateAlphaStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new CloudAlphaWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(120));

        var batteryEvents = new ConcurrentQueue<BatteryStatus>();
        driver.BatteryStatusChanged += (_, s) => batteryEvents.Enqueue(s);

        await driver.ConnectAsync();
        await driver.SetSidetoneEnabledAsync(true);
        Assert.Equal(false, driver.CachedIsCharging);

        // Power off (0x24 0x01) -> Standby, _lastIsCharging reset to null
        stream.EnqueueInputReport(ParseHex(CapturedEventPowerOffHex));
        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Standby);
        Assert.Null(driver.CachedIsCharging);
        Assert.Null(driver.IsBoomMicAttached);
        Assert.True(driver.SavedSidetoneEnabled);

        // Prepare updated battery & charging for post-wake refresh
        stream.BatteryReply = MakeFrame(0x0B, 68);
        stream.ChargingReply = MakeFrame(0x0C, 0x01);
        stream.SentReports.Clear();
        while (batteryEvents.TryDequeue(out _)) { }

        // Emit back-to-back 0x24 0x02 wake events to verify debounce coalescing
        stream.EnqueueInputReport(ParseHex(CapturedEventPowerOnHex));
        await Task.Delay(30);
        stream.EnqueueInputReport(ParseHex(CapturedEventPowerOnHex));

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        // Should not have sent wake queries yet during the settle window
        Assert.Empty(stream.SentReports);

        // Wait for coalesced wake refresh to complete
        await WaitUntilAsync(() =>
            driver.CachedIsCharging == true &&
            stream.SentReports.Any(r => r[2] == 0x10 && r[3] == 0x01));

        // Exactly one wake refresh batch was sent
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x0B));
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x0C));
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x05));
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x07));
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x09));
        Assert.Equal(1, stream.SentReports.Count(r => r[2] == 0x10 && r[3] == 0x01));
        Assert.Contains(batteryEvents, b => b.Percent == 68 && b.IsCharging);
    }

    [Fact]
    public async Task CapabilityAndUiGating_ConfiguresToggleOnlySidetonePresetsAndOptionalApo()
    {
        var stream = CreateAlphaStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new CloudAlphaWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(80));

        var prereqs = new StubPrereqs(apoInstalled: false);
        var dsp = new StubDspWriter();
        var applier = new ProfileApplierService(dsp, new StubSpatialService(), prereqs);
        var dispatcher = new SyncDispatcher();
        var endpoints = new StubAudioEndpoints();

        using var vm = new MainViewModel(
            driver,
            new SingleProfileStore(new UserProfile(
                Id: "flat",
                Name: "Flat",
                EqProfile: EqProfile.CreateFlat("Flat"),
                MicDspSettings: MicDspSettings.Default,
                SpatialMode: SpatialMode.Off)),
            endpoints,
            applier,
            dispatcher,
            new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero),
            new SpatialAudioViewModel(new StubFileDialog()),
            new MicrophoneViewModel(endpoints, applier, dispatcher, new StubTimer(), TimeSpan.Zero),
            new DeviceDiagnosticsViewModel(prereqs, dsp, new StubShell(), applier, dispatcher, TimeSpan.Zero));

        await vm.InitializeAsync();

        // Sidetone is strictly toggle-only (slider hidden)
        Assert.True(vm.DeviceDiagnostics.SupportsSidetoneToggle);
        Assert.False(vm.DeviceDiagnostics.SupportsSidetoneLevel);
        Assert.True(vm.DeviceDiagnostics.SupportsAnySidetone);
        Assert.Equal("Toggle Only (On / Off)", vm.DeviceDiagnostics.SidetoneHardwareModeSummary);
        Assert.Equal("SIDETONE STATE", vm.DeviceDiagnostics.SidetoneMonitoringSectionLabel);
        Assert.Equal("OFF", vm.DeviceDiagnostics.SidetoneHeroReadout);
        vm.DeviceDiagnostics.ApplySidetoneEnabledSilently(true);
        Assert.Equal("ON", vm.DeviceDiagnostics.SidetoneHeroReadout);

        // Sleep timer presets restricted strictly to [10, 20, 30]
        Assert.Equal([10, 20, 30], vm.DeviceDiagnostics.AutoPowerOffPresetOptions.Select(o => o.Minutes).ToArray());
        Assert.Equal(["10 min", "20 min", "30 min"], vm.DeviceDiagnostics.AutoPowerOffPresetOptions.Select(o => o.Label).ToArray());
        Assert.DoesNotContain(vm.DeviceDiagnostics.AutoPowerOffPresetOptions, o => o.Minutes == 0);

        // Voice prompts & boom mic status
        Assert.True(vm.DeviceDiagnostics.SupportsVoicePrompts);
        Assert.True(vm.DeviceDiagnostics.SupportsBoomMicDetection);
        Assert.True(vm.Microphone.SupportsBoomMicDetection);
        Assert.Equal("Connected", vm.Microphone.BoomMicStatusLabel);
        Assert.False(vm.Microphone.IsBoomMicDetached);

        stream.EnqueueInputReport(ParseHex(CapturedEventBoomMicDetachedHex));
        await WaitUntilAsync(() => vm.Microphone.IsBoomMicDetached);
        Assert.Equal("Detached", vm.Microphone.BoomMicStatusLabel);
        Assert.False(vm.Microphone.IsHardwareMicMuted); // Boom mic detach != mic mute

        stream.EnqueueInputReport(ParseHex(CapturedEventBoomMicAttachedHex));
        await WaitUntilAsync(() => vm.Microphone.IsBoomMicAttached == true);
        Assert.Equal("Attached", vm.Microphone.BoomMicStatusLabel);

        // SupportsHardwareEq == false; flat profile tolerates missing APO, non-flat requires APO
        Assert.False(vm.DeviceDiagnostics.SupportsHardwareEq);
        Assert.False(vm.ShowSoftwareEqApoNotice);
        Assert.Equal(0, dsp.WriteCallCount);
        vm.AudioEq.Bands[0].GainDb = 3.0;
        Assert.True(vm.ShowSoftwareEqApoNotice);
    }

    [Fact]
    public void EndpointMatcher_MatchesLocalizedNorwegianCloudAlphaWirelessEndpoints()
    {
        var playback = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{8932918e-2511-4d9b-8966-dec4252c6bf5}",
                "Hodetelefoner (HyperX Cloud Alpha Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless"),
        };

        var capture = new[]
        {
            new AudioEndpointInfo(
                "{0.0.1.00000000}.{693d119c-c835-4e43-885a-459825b2fddd}",
                "Mikrofon (HyperX Cloud Alpha Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless"),
        };

        AudioEndpointInfo? pbMatch = HeadsetEndpointMatcher.FindBestMatch(
            playback,
            HeadsetAudioTarget.CloudAlphaWireless.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        AudioEndpointInfo? capMatch = HeadsetEndpointMatcher.FindBestMatch(
            capture,
            HeadsetAudioTarget.CloudAlphaWireless.EndpointNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);

        Assert.NotNull(pbMatch);
        Assert.Equal("{8932918e-2511-4d9b-8966-dec4252c6bf5}", pbMatch.EndpointGuid);
        Assert.NotNull(capMatch);
        Assert.Equal("{693d119c-c835-4e43-885a-459825b2fddd}", capMatch.EndpointGuid);
    }

    private static FakeInterruptStream CreateAlphaStream()
    {
        var stream = new FakeInterruptStream(maxIn: 31, maxOut: 31)
        {
            BatteryReply = ParseHex(CapturedGetBattery44Hex),
            ChargingReply = ParseHex(CapturedGetChargingOffHex),
        };
        stream.OnWriteAction = frame =>
        {
            if (frame.Length < 4 || frame[0] != 0x21 || frame[1] != 0xBB)
            {
                return;
            }

            switch (frame[2])
            {
                case CloudAlphaWirelessProtocol.CommandGetConnection:
                    stream.EnqueueInputReport(ParseHex(CapturedGetConnConnectedHex));
                    break;
                case CloudAlphaWirelessProtocol.CommandGetMicMute:
                    stream.EnqueueInputReport(ParseHex(CapturedGetMicUnmutedHex));
                    break;
                case CloudAlphaWirelessProtocol.CommandGetSleepTimer:
                    stream.EnqueueInputReport(ParseHex(CapturedGetSleep30Hex));
                    break;
                case CloudAlphaWirelessProtocol.CommandGetVoicePrompts:
                    stream.EnqueueInputReport(ParseHex(CapturedGetVoicePromptsOnHex));
                    break;
                case CloudAlphaWirelessProtocol.CommandGetBattery:
                    stream.EnqueueInputReport(stream.BatteryReply);
                    break;
                case CloudAlphaWirelessProtocol.CommandGetCharging:
                    stream.EnqueueInputReport(stream.ChargingReply);
                    break;
            }
        };
        return stream;
    }

    private static void AssertFramePrefix(byte[] frame, byte expectedOpcode, byte expectedArg)
    {
        Assert.Equal(31, frame.Length);
        Assert.Equal(0x21, frame[0]);
        Assert.Equal(0xBB, frame[1]);
        Assert.Equal(expectedOpcode, frame[2]);
        Assert.Equal(expectedArg, frame[3]);
        Assert.All(frame.Skip(4), b => Assert.Equal(0x00, b));
    }

    private static byte[] MakeFrame(byte opcode, byte arg)
    {
        var frame = new byte[31];
        frame[0] = 0x21;
        frame[1] = 0xBB;
        frame[2] = opcode;
        frame[3] = arg;
        return frame;
    }

    private static byte[] ParseHex(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static s => Convert.ToByte(s, 16))
            .ToArray();

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(condition(), "Timed out waiting for expected condition.");
    }

    private sealed class RecordingTraceLogger : IHidTraceLogger
    {
        public bool IsEnabled { get; set; } = true;
        public string LogFilePath => "memory";
        public ConcurrentQueue<string> InfoMessages { get; } = new();
        public void LogTx(string deviceLabel, ReadOnlySpan<byte> report) { }
        public void LogRx(string deviceLabel, ReadOnlySpan<byte> report) { }
        public void LogTimeout(string deviceLabel, string operation, TimeSpan timeout) { }
        public void LogInfo(string deviceLabel, string message) => InfoMessages.Enqueue(message);
    }

    private sealed class FakeInterruptStream(int maxIn, int maxOut) : IHidInterruptStream
    {
        private readonly BlockingCollection<byte[]> _incoming = new();
        private volatile bool _disposed;

        public string DevicePath { get; } = @"\\?\hid#vid_03f0&pid_098d&mi_03&col01#test";
        public int MaxInputReportLength { get; } = maxIn;
        public int MaxOutputReportLength { get; } = maxOut;
        public bool IsDisposed => _disposed;
        public byte[] BatteryReply { get; set; } = MakeFrame(0x0B, 50);
        public byte[] ChargingReply { get; set; } = MakeFrame(0x0C, 0x00);
        public List<byte[]> SentReports { get; } = [];
        public Action<byte[]>? OnWriteAction { get; set; }

        public void EnqueueInputReport(byte[] report)
        {
            if (!_disposed)
            {
                _incoming.Add(report.ToArray());
            }
        }

        public void Write(byte[] buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            byte[] copy = buffer.ToArray();
            SentReports.Add(copy);
            OnWriteAction?.Invoke(copy);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_incoming.TryTake(out byte[]? next, millisecondsTimeout: 50))
            {
                int toCopy = Math.Min(count, next.Length);
                Buffer.BlockCopy(next, 0, buffer, offset, toCopy);
                return toCopy;
            }

            throw new TimeoutException();
        }

        public void Dispose()
        {
            _disposed = true;
            _incoming.CompleteAdding();
        }
    }

    private sealed class FakeInterruptTransport : IHidInterruptTransport
    {
        public FakeInterruptStream? CurrentStream { get; set; }
        public bool IsPresent { get; set; }
#pragma warning disable CS0067
        public event EventHandler? DevicesChanged;
#pragma warning restore CS0067

        public bool TryOpenInterruptStream(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int minimumInputReportLength,
            int minimumOutputReportLength,
            byte? requiredReportId,
            [NotNullWhen(true)] out IHidInterruptStream? stream)
        {
            if (IsPresent &&
                vendorId == CloudAlphaWirelessProtocol.VendorId &&
                productId == CloudAlphaWirelessProtocol.ProductId &&
                usagePage == CloudAlphaWirelessProtocol.TargetUsagePage &&
                usage == CloudAlphaWirelessProtocol.TargetUsage &&
                requiredReportId == CloudAlphaWirelessProtocol.ReportId &&
                CurrentStream is not null &&
                CurrentStream.MaxInputReportLength >= minimumInputReportLength &&
                CurrentStream.MaxOutputReportLength >= minimumOutputReportLength)
            {
                stream = CurrentStream;
                return true;
            }

            stream = null;
            return false;
        }

        public bool IsInterruptDevicePresent(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int minimumInputReportLength,
            int minimumOutputReportLength,
            byte? requiredReportId,
            string? devicePath = null) =>
            IsPresent &&
            CurrentStream is not null &&
            CurrentStream.MaxInputReportLength == minimumInputReportLength &&
            CurrentStream.MaxOutputReportLength == minimumOutputReportLength;
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class StubTimer : IPeakMeterTimer
    {
#pragma warning disable CS0067
        public event EventHandler? Tick;
#pragma warning restore CS0067
        public bool IsRunning => false;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class StubFileDialog : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PickExecutableFileAsync(string executableFilterName, string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class StubShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrereqs(bool apoInstalled) : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(apoInstalled, apoInstalled ? @"C:\APO" : null, apoInstalled, apoInstalled, null, false, null, []);
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public int WriteCallCount { get; private set; }
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() => WriteCallCount++;
        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) { WriteCallCount++; return Task.CompletedTask; }
        public Task ApplyPlaybackAsync(EqProfile eqProfile, SpatialMode spatialMode = SpatialMode.Off, string? heSuViWavPath = null, CancellationToken cancellationToken = default) { WriteCallCount++; return Task.CompletedTask; }
        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default) { WriteCallCount++; return Task.CompletedTask; }
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) { WriteCallCount++; return Task.CompletedTask; }
    }

    private sealed class StubSpatialService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default) => Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off]);
    }

    private sealed class StubAudioEndpoints : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(0.5f);
        public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public float GetPeakLevel(string endpointId) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class SingleProfileStore(UserProfile profile) : IProfileStore
    {
        private string? _activeId = profile.Id;
        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<UserProfile>>([profile]);
        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) => Task.FromResult<UserProfile?>(profile);
        public Task SaveAsync(UserProfile p, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(_activeId);
        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default) { _activeId = profileId; return Task.CompletedTask; }
    }
}
