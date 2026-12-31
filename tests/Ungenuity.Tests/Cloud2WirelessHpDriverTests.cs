using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class Cloud2WirelessHpDriverTests
{
    [Fact]
    public void ProtocolBuilders_ProduceExact20ByteZeroPaddedFrames()
    {
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetWirelessState(), 0x01, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetBattery(), 0x02, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetChargeStatus(), 0x03, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetMicMute(), 0x05, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetSidetoneEnabled(), 0x06, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetAutoPowerOff(), 0x07, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildGetMicBoomStatus(), 0x08, 0x00);

        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetSidetoneEnabled(false), 0x21, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetSidetoneEnabled(true), 0x21, 0x01);

        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(0), 0x22, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(10), 0x22, 10);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(20), 0x22, 20);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(30), 0x22, 30);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(-5), 0x22, 0x00);
        AssertTxFrame(Cloud2WirelessHpProtocol.BuildSetAutoPowerOff(999), 0x22, 0xFF);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x7F)]
    public void ProtocolParsers_ParseAllVerifiedResponses_AndIgnoreByte17Noise(byte noiseByte)
    {
        // 0x01 Wireless state
        Assert.True(Cloud2WirelessHpProtocol.TryParseWirelessState(
            MakeFrame(0x01, 0x01, noiseByte), out var wirelessState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpWirelessState.Connected, wirelessState);

        Assert.True(Cloud2WirelessHpProtocol.TryParseWirelessState(
            MakeFrame(0x01, 0x03, noiseByte), out wirelessState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpWirelessState.PoweredOff, wirelessState);

        Assert.False(Cloud2WirelessHpProtocol.TryParseWirelessState(
            MakeFrame(0x01, 0x02, noiseByte), out _));
        Assert.False(Cloud2WirelessHpProtocol.TryParseWirelessState(
            MakeFrame(0x01, 0x00, noiseByte), out _));

        // 0x02 Battery (big-endian uint16 voltage mV in bytes[5..6], percent in byte[7]; non-zero byte[4] tolerated)
        byte[] batteryFrame = MakeBatteryFrame(voltageMv: 4012, percent: 87, byte4: 0x01, noiseByte: noiseByte);
        Assert.True(Cloud2WirelessHpProtocol.TryParseBatteryReport(batteryFrame, out var reading));
        Assert.Equal(4012, reading.VoltageMv);
        Assert.Equal(87, reading.Percent);

        Assert.False(Cloud2WirelessHpProtocol.TryParseBatteryReport(
            MakeBatteryFrame(voltageMv: 0, percent: 50, byte4: 0x00, noiseByte: noiseByte), out _));
        Assert.False(Cloud2WirelessHpProtocol.TryParseBatteryReport(
            MakeBatteryFrame(voltageMv: 3900, percent: 101, byte4: 0x00, noiseByte: noiseByte), out _));
        Assert.False(Cloud2WirelessHpProtocol.TryParseBatteryReport(
            [0x06, 0xFF, 0xBB, 0x02, 0x00, 0x0F, 0xAC], out _));

        // 0x03 Charge status
        Assert.True(Cloud2WirelessHpProtocol.TryParseChargeStatus(
            MakeFrame(0x03, 0x00, noiseByte), out var chargeState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.NotCharging, chargeState);
        Assert.False(Cloud2WirelessHpProtocol.IsActivelyCharging(chargeState));

        Assert.True(Cloud2WirelessHpProtocol.TryParseChargeStatus(
            MakeFrame(0x03, 0x01, noiseByte), out chargeState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.Charging, chargeState);
        Assert.True(Cloud2WirelessHpProtocol.IsActivelyCharging(chargeState));

        Assert.True(Cloud2WirelessHpProtocol.TryParseChargeStatus(
            MakeFrame(0x03, 0x02, noiseByte), out chargeState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.Full, chargeState);
        Assert.False(Cloud2WirelessHpProtocol.IsActivelyCharging(chargeState));

        Assert.True(Cloud2WirelessHpProtocol.TryParseChargeStatus(
            MakeFrame(0x03, 0x03, noiseByte), out chargeState));
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.Error, chargeState);
        Assert.False(Cloud2WirelessHpProtocol.IsActivelyCharging(chargeState));

        Assert.False(Cloud2WirelessHpProtocol.TryParseChargeStatus(
            MakeFrame(0x03, 0x04, noiseByte), out _));

        // 0x05 & 0x20 Mic mute
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicMute(MakeFrame(0x05, 0x00, noiseByte), out bool muted));
        Assert.False(muted);
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicMute(MakeFrame(0x05, 0x01, noiseByte), out muted));
        Assert.True(muted);
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicMute(MakeFrame(0x20, 0x00, noiseByte), out muted));
        Assert.False(muted);
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicMute(MakeFrame(0x20, 0x01, noiseByte), out muted));
        Assert.True(muted);
        Assert.False(Cloud2WirelessHpProtocol.TryParseMicMute(MakeFrame(0x05, 0x02, noiseByte), out _));

        // 0x06 & 0x21 Sidetone
        Assert.True(Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(MakeFrame(0x06, 0x00, noiseByte), out bool st));
        Assert.False(st);
        Assert.True(Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(MakeFrame(0x06, 0x01, noiseByte), out st));
        Assert.True(st);
        Assert.True(Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(MakeFrame(0x21, 0x00, noiseByte), out st));
        Assert.False(st);
        Assert.True(Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(MakeFrame(0x21, 0x01, noiseByte), out st));
        Assert.True(st);
        Assert.False(Cloud2WirelessHpProtocol.TryParseSidetoneEnabled(MakeFrame(0x06, 0x02, noiseByte), out _));

        // 0x07 & 0x22 Auto power-off minutes
        foreach (int expectedMinutes in new[] { 0, 10, 20, 30 })
        {
            Assert.True(Cloud2WirelessHpProtocol.TryParseAutoPowerOffMinutes(
                MakeFrame(0x07, (byte)expectedMinutes, noiseByte), out int mins));
            Assert.Equal(expectedMinutes, mins);

            Assert.True(Cloud2WirelessHpProtocol.TryParseAutoPowerOffMinutes(
                MakeFrame(0x22, (byte)expectedMinutes, noiseByte), out mins));
            Assert.Equal(expectedMinutes, mins);
        }

        // 0x08 Mic boom status
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicBoomAttached(MakeFrame(0x08, 0x01, noiseByte), out bool attached));
        Assert.True(attached);
        Assert.True(Cloud2WirelessHpProtocol.TryParseMicBoomAttached(MakeFrame(0x08, 0x00, noiseByte), out attached));
        Assert.False(attached);
        Assert.False(Cloud2WirelessHpProtocol.TryParseMicBoomAttached(MakeFrame(0x08, 0x02, noiseByte), out _));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x7F)]
    public void TryParseUnsolicitedEvent_AcceptsVerifiedAsyncOpcodesAndRejectsSolicitedOrExcluded(byte noiseByte)
    {
        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x01, 0x01, noiseByte), out var evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.WirelessState, evt.Kind);
        Assert.Equal(Cloud2WirelessHpProtocol.HpWirelessState.Connected, evt.WirelessState);
        Assert.True(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x01, 0x03, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.WirelessState, evt.Kind);
        Assert.Equal(Cloud2WirelessHpProtocol.HpWirelessState.PoweredOff, evt.WirelessState);
        Assert.False(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x03, 0x01, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.ChargeStatus, evt.Kind);
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.Charging, evt.ChargingState);
        Assert.True(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x03, 0x00, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.ChargeStatus, evt.Kind);
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.NotCharging, evt.ChargingState);
        Assert.False(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x03, 0x03, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.ChargeStatus, evt.Kind);
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.Error, evt.ChargingState);
        Assert.False(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x08, 0x00, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.MicBoom, evt.Kind);
        Assert.False(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x08, 0x01, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.MicBoom, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x20, 0x01, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.MicMute, evt.Kind);
        Assert.True(evt.BoolValue);

        Assert.True(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(MakeFrame(0x21, 0x01, noiseByte), out evt));
        Assert.Equal(Cloud2WirelessHpProtocol.HpEventKind.Sidetone, evt.Kind);
        Assert.True(evt.BoolValue);

        // Solicited-only and excluded opcodes must return false
        foreach (byte rejectedOpcode in new byte[] { 0x02, 0x05, 0x06, 0x07, 0x09, 0x0B, 0x23 })
        {
            Assert.False(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent(
                MakeFrame(rejectedOpcode, 0x01, noiseByte), out _));
        }

        // Bad header / short frame
        Assert.False(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent([0x06, 0xFF, 0xAA, 0x01, 0x01], out _));
        Assert.False(Cloud2WirelessHpProtocol.TryParseUnsolicitedEvent([0x06, 0xFF, 0xBB, 0x01], out _));
    }

    [Fact]
    public async Task ConnectAsync_RejectsNon20ByteInterfaces()
    {
        var shortTransport = new FakeInterruptTransport
        {
            CurrentStream = new FakeInterruptStream(maxIn: 2, maxOut: 0),
            IsPresent = true,
        };
        await using var shortDriver = new Cloud2WirelessHpDriver(
            shortTransport,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);
        await Assert.ThrowsAsync<IOException>(() => shortDriver.ConnectAsync());
        Assert.Equal(HeadsetConnectionState.Disconnected, shortDriver.ConnectionState);

        var wrongLengthTransport = new FakeInterruptTransport
        {
            CurrentStream = new FakeInterruptStream(maxIn: 64, maxOut: 64),
            IsPresent = true,
        };
        await using var wrongLengthDriver = new Cloud2WirelessHpDriver(
            wrongLengthTransport,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);
        await Assert.ThrowsAsync<IOException>(() => wrongLengthDriver.ConnectAsync());
        Assert.Equal(HeadsetConnectionState.Disconnected, wrongLengthDriver.ConnectionState);
    }

    [Fact]
    public async Task ConnectAsync_WhenConnected_QueriesAllVerifiedState_LogsTrace_AndNeverSendsExcludedOpcodes()
    {
        var traceLogger = new RecordingTraceLogger();
        var stream = CreateHpStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud2WirelessHpDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromSeconds(2),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(80));

        BatteryStatus? lastBatteryStatus = null;
        driver.BatteryStatusChanged += (_, s) => lastBatteryStatus = s;

        bool? lastMicMute = null;
        driver.HardwareMicMuteChanged += (_, m) => lastMicMute = m;

        bool? lastBoomMic = null;
        driver.BoomMicAttachedChanged += (_, a) => lastBoomMic = a;

        int sidetoneEventCount = 0;
        bool? lastSidetone = null;
        driver.SidetoneEnabledChanged += (_, enabled) =>
        {
            sidetoneEventCount++;
            lastSidetone = enabled;
        };

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Equal(3980, driver.CachedBatteryVoltageMv);
        Assert.Equal(Cloud2WirelessHpProtocol.HpChargingState.NotCharging, driver.CachedChargingState);
        Assert.Equal(false, driver.CachedIsCharging);
        Assert.NotNull(lastBatteryStatus);
        Assert.Equal(78, lastBatteryStatus.Percent);
        Assert.False(lastBatteryStatus.IsCharging);
        Assert.False(driver.IsHardwareMicMuted);
        Assert.False(lastMicMute);
        Assert.True(driver.IsBoomMicAttached);
        Assert.True(lastBoomMic);
        Assert.False(driver.CachedSidetoneEnabled);
        Assert.False(lastSidetone);
        Assert.Equal(20, driver.CachedAutoPowerOffMinutes);

        // Verify exact initial GET sequence and absence of excluded opcodes (0x09, 0x0B, 0x23)
        byte[] sentOpcodes = stream.SentReports.Select(static r => r[3]).ToArray();
        Assert.Contains((byte)0x01, sentOpcodes);
        Assert.Contains((byte)0x02, sentOpcodes);
        Assert.Contains((byte)0x03, sentOpcodes);
        Assert.Contains((byte)0x05, sentOpcodes);
        Assert.Contains((byte)0x06, sentOpcodes);
        Assert.Contains((byte)0x07, sentOpcodes);
        Assert.Contains((byte)0x08, sentOpcodes);
        Assert.DoesNotContain((byte)0x09, sentOpcodes);
        Assert.DoesNotContain((byte)0x0B, sentOpcodes);
        Assert.DoesNotContain((byte)0x23, sentOpcodes);

        // Verify trace logger recorded TX, RX, and INFO
        Assert.NotEmpty(traceLogger.TxReports);
        Assert.NotEmpty(traceLogger.RxReports);
        Assert.NotEmpty(traceLogger.InfoMessages);

        // Sidetone GET/SET and deduplicated async earcup 0x21 updates
        Assert.False(await driver.GetSidetoneEnabledAsync());
        Assert.Equal(1, sidetoneEventCount);
        await driver.SetSidetoneEnabledAsync(true);
        Assert.True(driver.CachedSidetoneEnabled);
        Assert.True(lastSidetone);
        Assert.Equal(2, sidetoneEventCount);
        Assert.Contains(stream.SentReports, static r => r[0] == 0x06 && r[1] == 0xFF && r[2] == 0xBB && r[3] == 0x21 && r[4] == 0x01);

        // Duplicate 0x21 0x01 does not fire redundant event
        stream.EnqueueInputReport(MakeFrame(0x21, 0x01, noiseByte: 0x7F));
        await Task.Delay(60);
        Assert.Equal(2, sidetoneEventCount);

        // Earcup 3s hold toggles sidetone off via async 0x21 0x00
        stream.EnqueueInputReport(MakeFrame(0x21, 0x00, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.CachedSidetoneEnabled == false && lastSidetone == false && sidetoneEventCount == 3);

        // Gain level APIs must throw NotSupportedException
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.GetSidetoneLevelAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.SetSidetoneLevelAsync(50));

        // Auto power-off GET/SET (0, 10, 20, 30)
        Assert.Equal(20, await driver.GetAutoPowerOffMinutesAsync());
        foreach (int mins in new[] { 0, 10, 30, 10 })
        {
            await driver.SetAutoPowerOffMinutesAsync(mins);
            Assert.Equal(mins, driver.CachedAutoPowerOffMinutes);
            Assert.Contains(stream.SentReports, r => r[3] == 0x22 && r[4] == (byte)mins);
        }

        // Async charge status: plug (03 01), full (03 02), error (03 03), unplug (03 00)
        stream.EnqueueInputReport(MakeFrame(0x03, 0x01, noiseByte: 0x7F));
        await WaitUntilAsync(() =>
            driver.CachedChargingState == Cloud2WirelessHpProtocol.HpChargingState.Charging &&
            driver.CachedIsCharging == true &&
            lastBatteryStatus?.IsCharging == true);

        stream.EnqueueInputReport(MakeFrame(0x03, 0x02, noiseByte: 0x7F));
        await WaitUntilAsync(() =>
            driver.CachedChargingState == Cloud2WirelessHpProtocol.HpChargingState.Full &&
            driver.CachedIsCharging == false);

        stream.EnqueueInputReport(MakeFrame(0x03, 0x03, noiseByte: 0x7F));
        await WaitUntilAsync(() =>
            driver.CachedChargingState == Cloud2WirelessHpProtocol.HpChargingState.Error &&
            traceLogger.InfoMessages.Any(static m => m.Contains("03 03", StringComparison.Ordinal)));

        stream.EnqueueInputReport(MakeFrame(0x03, 0x00, noiseByte: 0x7F));
        await WaitUntilAsync(() =>
            driver.CachedChargingState == Cloud2WirelessHpProtocol.HpChargingState.NotCharging &&
            driver.CachedIsCharging == false);

        // Async mic mute (0x20) and boom mic (0x08)
        stream.EnqueueInputReport(MakeFrame(0x20, 0x01, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.IsHardwareMicMuted == true && lastMicMute == true);
        stream.EnqueueInputReport(MakeFrame(0x20, 0x00, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.IsHardwareMicMuted == false && lastMicMute == false);

        stream.EnqueueInputReport(MakeFrame(0x08, 0x00, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.IsBoomMicAttached == false && lastBoomMic == false);
        stream.EnqueueInputReport(MakeFrame(0x08, 0x01, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.IsBoomMicAttached == true && lastBoomMic == true);
    }

    [Fact]
    public async Task ConnectAsync_WhenPoweredOff_EntersStandbyAndSkipsBatteryAndChargeQueries()
    {
        var stream = CreateHpStream();
        stream.WirelessStateReply = MakeFrame(0x01, 0x03, noiseByte: 0x7F);
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud2WirelessHpDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(150),
            fallbackPollInterval: TimeSpan.FromMilliseconds(50),
            wakeRefreshDelay: TimeSpan.FromMilliseconds(80));

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);
        Assert.Equal([0x01], stream.SentReports.Select(static r => r[3]).ToArray());

        await Task.Delay(150);
        Assert.DoesNotContain(stream.SentReports, static r => r[3] is 0x02 or 0x03);

        await Assert.ThrowsAsync<InvalidOperationException>(() => driver.GetBatteryPercentAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => driver.IsChargingAsync());
        Assert.DoesNotContain(stream.SentReports, static r => r[3] is 0x02 or 0x03);
    }

    [Fact]
    public async Task PowerOffSkipsPolls_ChargeEventDoesNotWake_AndPowerOnCoalescesFullResync()
    {
        var stream = CreateHpStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud2WirelessHpDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(200),
            fallbackPollInterval: TimeSpan.FromMilliseconds(60),
            wakeRefreshDelay: TimeSpan.FromMilliseconds(250));

        BatteryStatus? lastBatteryStatus = null;
        driver.BatteryStatusChanged += (_, s) => lastBatteryStatus = s;
        bool? lastSidetone = null;
        driver.SidetoneEnabledChanged += (_, enabled) => lastSidetone = enabled;
        bool? lastBoomMic = null;
        driver.BoomMicAttachedChanged += (_, attached) => lastBoomMic = attached;
        bool? lastMicMute = null;
        driver.HardwareMicMuteChanged += (_, muted) => lastMicMute = muted;

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        // Power off (01 03) -> Standby, telemetry cleared
        stream.EnqueueInputReport(MakeFrame(0x01, 0x03, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Standby);
        Assert.Null(driver.CachedBatteryVoltageMv);
        Assert.Null(driver.CachedChargingState);
        Assert.Null(driver.CachedIsCharging);
        Assert.Null(driver.CachedSidetoneEnabled);
        Assert.Null(driver.CachedAutoPowerOffMinutes);
        Assert.Null(driver.IsHardwareMicMuted);
        Assert.Null(driver.IsBoomMicAttached);

        stream.SentReports.Clear();

        // USB-C plug while powered off (03 01) updates charge state but does NOT transition to Connected or poll battery
        stream.EnqueueInputReport(MakeFrame(0x03, 0x01, noiseByte: 0x7F));
        await WaitUntilAsync(() => driver.CachedChargingState == Cloud2WirelessHpProtocol.HpChargingState.Charging);
        await Task.Delay(160);
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);
        Assert.Empty(stream.SentReports);

        // Prepare updated state returned after wake
        stream.BatteryReply = MakeBatteryFrame(voltageMv: 4120, percent: 94, byte4: 0x01, noiseByte: 0x7F);
        stream.ChargeStatusReply = MakeFrame(0x03, 0x01, noiseByte: 0x7F);
        stream.MicMuteReply = MakeFrame(0x05, 0x01, noiseByte: 0x7F);
        stream.SidetoneReply = MakeFrame(0x06, 0x01, noiseByte: 0x7F);
        stream.AutoPowerOffReply = MakeFrame(0x07, 30, noiseByte: 0x7F);
        stream.MicBoomReply = MakeFrame(0x08, 0x00, noiseByte: 0x7F);

        // Emit back-to-back async power-on (01 01) frames to verify coalesced resync
        var wokeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.ConnectionStateChanged += (_, state) =>
        {
            if (state == HeadsetConnectionState.Connected)
            {
                wokeTcs.TrySetResult(true);
            }
        };

        stream.EnqueueInputReport(MakeFrame(0x01, 0x01, noiseByte: 0x7F));
        await wokeTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stream.EnqueueInputReport(MakeFrame(0x01, 0x01, noiseByte: 0x7F));

        await WaitUntilAsync(() =>
            driver.CachedBatteryVoltageMv == 4120 &&
            driver.CachedAutoPowerOffMinutes == 30 &&
            driver.CachedSidetoneEnabled == true &&
            driver.IsHardwareMicMuted == true &&
            driver.IsBoomMicAttached == false);

        // Verify all 6 state queries ran exactly once in the wake resync batch (before periodic polls)
        Assert.True(stream.SentReports.Count(static r => r[3] == 0x02) >= 1);
        Assert.True(stream.SentReports.Count(static r => r[3] == 0x03) >= 1);
        Assert.Equal(1, stream.SentReports.Count(static r => r[3] == 0x05));
        Assert.Equal(1, stream.SentReports.Count(static r => r[3] == 0x06));
        Assert.Equal(1, stream.SentReports.Count(static r => r[3] == 0x07));
        Assert.Equal(1, stream.SentReports.Count(static r => r[3] == 0x08));

        Assert.Equal(94, lastBatteryStatus?.Percent);
        Assert.True(lastBatteryStatus?.IsCharging);
        Assert.True(lastSidetone);
        Assert.True(lastMicMute);
        Assert.False(lastBoomMic);
    }

    [Fact]
    public async Task PollBatteryTimeout_TransitionsToStandby_LogsTimeout_AndSkipsChargePoll()
    {
        var traceLogger = new RecordingTraceLogger();
        var stream = CreateHpStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud2WirelessHpDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: TimeSpan.FromMilliseconds(80),
            wakeRefreshDelay: TimeSpan.FromMilliseconds(80));

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        stream.SentReports.Clear();
        stream.SuppressBatteryReply = true;

        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Standby);

        Assert.Contains(stream.SentReports, static r => r[3] == 0x02);
        Assert.DoesNotContain(stream.SentReports, static r => r[3] == 0x03);
        Assert.NotEmpty(traceLogger.Timeouts);
    }

    [Fact]
    public async Task CapabilityAndUiGating_ConfiguresToggleOnlySidetoneBoomMicAndNoSurround()
    {
        var stream = CreateHpStream();
        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud2WirelessHpDriver(
            transport,
            queryTimeout: TimeSpan.FromSeconds(2),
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

        Assert.Equal(Cloud2WirelessHpDriver.DefaultDisplayName, vm.DeviceDiagnostics.DeviceDisplayName);
        Assert.True(vm.DeviceDiagnostics.SupportsSidetoneToggle);
        Assert.False(vm.DeviceDiagnostics.SupportsSidetoneLevel);
        Assert.True(vm.DeviceDiagnostics.SupportsBatteryStatus);
        Assert.True(vm.DeviceDiagnostics.SupportsAutoPowerOff);
        Assert.True(vm.DeviceDiagnostics.SupportsHardwareMicMuteEvents);
        Assert.True(vm.DeviceDiagnostics.SupportsBoomMicDetection);
        Assert.False(vm.DeviceDiagnostics.SupportsHardwareSurroundStatus);
        Assert.False(vm.DeviceDiagnostics.SupportsVoicePrompts);
        Assert.False(vm.DeviceDiagnostics.SupportsHardwareEq);
        Assert.Equal([0, 10, 20, 30], vm.DeviceDiagnostics.AutoPowerOffPresetOptions.Select(static o => o.Minutes).ToArray());

        Assert.True(vm.Microphone.SupportsBoomMicDetection);
        Assert.True(vm.Microphone.IsBoomMicAttached);

        stream.EnqueueInputReport(MakeFrame(0x08, 0x00, noiseByte: 0x7F));
        await WaitUntilAsync(() => vm.Microphone.IsBoomMicDetached);
        Assert.Equal("Detached", vm.Microphone.BoomMicStatusLabel);

        stream.EnqueueInputReport(MakeFrame(0x21, 0x01, noiseByte: 0x7F));
        await WaitUntilAsync(() => vm.DeviceDiagnostics.SidetoneEnabled);
    }

    private static FakeInterruptStream CreateHpStream()
    {
        var stream = new FakeInterruptStream(maxIn: 20, maxOut: 20)
        {
            WirelessStateReply = MakeFrame(0x01, 0x01, noiseByte: 0x7F),
            BatteryReply = MakeBatteryFrame(voltageMv: 3980, percent: 78, byte4: 0x00, noiseByte: 0x7F),
            ChargeStatusReply = MakeFrame(0x03, 0x00, noiseByte: 0x7F),
            MicMuteReply = MakeFrame(0x05, 0x00, noiseByte: 0x7F),
            SidetoneReply = MakeFrame(0x06, 0x00, noiseByte: 0x7F),
            AutoPowerOffReply = MakeFrame(0x07, 20, noiseByte: 0x7F),
            MicBoomReply = MakeFrame(0x08, 0x01, noiseByte: 0x7F),
        };

        stream.OnWriteAction = frame =>
        {
            if (frame.Length < 5 || frame[0] != 0x06 || frame[1] != 0xFF || frame[2] != 0xBB)
            {
                return;
            }

            switch (frame[3])
            {
                case Cloud2WirelessHpProtocol.CommandWirelessState:
                    stream.EnqueueInputReport(stream.WirelessStateReply);
                    break;
                case Cloud2WirelessHpProtocol.CommandGetBattery:
                    if (!stream.SuppressBatteryReply)
                    {
                        stream.EnqueueInputReport(stream.BatteryReply);
                    }
                    break;
                case Cloud2WirelessHpProtocol.CommandChargeStatus:
                    stream.EnqueueInputReport(stream.ChargeStatusReply);
                    break;
                case Cloud2WirelessHpProtocol.CommandGetMicMute:
                    stream.EnqueueInputReport(stream.MicMuteReply);
                    break;
                case Cloud2WirelessHpProtocol.CommandGetSidetone:
                    stream.EnqueueInputReport(stream.SidetoneReply);
                    break;
                case Cloud2WirelessHpProtocol.CommandGetAutoPowerOff:
                    stream.EnqueueInputReport(stream.AutoPowerOffReply);
                    break;
                case Cloud2WirelessHpProtocol.CommandMicBoomStatus:
                    stream.EnqueueInputReport(stream.MicBoomReply);
                    break;
            }
        };

        return stream;
    }

    private static void AssertTxFrame(byte[] frame, byte expectedCmd, byte expectedParam)
    {
        Assert.Equal(20, frame.Length);
        Assert.Equal(0x06, frame[0]);
        Assert.Equal(0xFF, frame[1]);
        Assert.Equal(0xBB, frame[2]);
        Assert.Equal(expectedCmd, frame[3]);
        Assert.Equal(expectedParam, frame[4]);
        Assert.All(frame.Skip(5), static b => Assert.Equal(0x00, b));
    }

    private static byte[] MakeFrame(byte cmd, byte param, byte noiseByte = 0x00)
    {
        var frame = new byte[20];
        frame[0] = 0x06;
        frame[1] = 0xFF;
        frame[2] = 0xBB;
        frame[3] = cmd;
        frame[4] = param;
        frame[17] = noiseByte;
        return frame;
    }

    private static byte[] MakeBatteryFrame(int voltageMv, byte percent, byte byte4 = 0x00, byte noiseByte = 0x00)
    {
        var frame = new byte[20];
        frame[0] = 0x06;
        frame[1] = 0xFF;
        frame[2] = 0xBB;
        frame[3] = Cloud2WirelessHpProtocol.CommandGetBattery;
        frame[4] = byte4;
        frame[5] = (byte)((voltageMv >> 8) & 0xFF);
        frame[6] = (byte)(voltageMv & 0xFF);
        frame[7] = percent;
        frame[17] = noiseByte;
        return frame;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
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
        public ConcurrentQueue<byte[]> TxReports { get; } = new();
        public ConcurrentQueue<byte[]> RxReports { get; } = new();
        public ConcurrentQueue<string> Timeouts { get; } = new();
        public ConcurrentQueue<string> InfoMessages { get; } = new();

        public void LogTx(string deviceLabel, ReadOnlySpan<byte> report) => TxReports.Enqueue(report.ToArray());
        public void LogRx(string deviceLabel, ReadOnlySpan<byte> report) => RxReports.Enqueue(report.ToArray());
        public void LogTimeout(string deviceLabel, string operation, TimeSpan timeout) => Timeouts.Enqueue(operation);
        public void LogInfo(string deviceLabel, string message) => InfoMessages.Enqueue(message);
    }

    private sealed class FakeInterruptStream(int maxIn, int maxOut) : IHidInterruptStream
    {
        private readonly BlockingCollection<byte[]> _incoming = new();
        private volatile bool _disposed;

        public string DevicePath { get; } = @"\\?\hid#vid_03f0&pid_018b&mi_03&col01#test";
        public int MaxInputReportLength { get; } = maxIn;
        public int MaxOutputReportLength { get; } = maxOut;
        public bool SuppressBatteryReply { get; set; }
        public byte[] WirelessStateReply { get; set; } = MakeFrame(0x01, 0x01);
        public byte[] BatteryReply { get; set; } = MakeBatteryFrame(3980, 78);
        public byte[] ChargeStatusReply { get; set; } = MakeFrame(0x03, 0x00);
        public byte[] MicMuteReply { get; set; } = MakeFrame(0x05, 0x00);
        public byte[] SidetoneReply { get; set; } = MakeFrame(0x06, 0x00);
        public byte[] AutoPowerOffReply { get; set; } = MakeFrame(0x07, 20);
        public byte[] MicBoomReply { get; set; } = MakeFrame(0x08, 0x01);
        public ConcurrentQueue<byte[]> SentReports { get; } = new();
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
            SentReports.Enqueue(copy);
            OnWriteAction?.Invoke(copy);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FakeInterruptStream));
            }

            try
            {
                if (_incoming.TryTake(out byte[]? next, Timeout.Infinite))
                {
                    int toCopy = Math.Min(count, next.Length);
                    Buffer.BlockCopy(next, 0, buffer, offset, toCopy);
                    return toCopy;
                }
            }
            catch (InvalidOperationException) when (_disposed)
            {
                throw new ObjectDisposedException(nameof(FakeInterruptStream));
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
                vendorId == Cloud2WirelessHpProtocol.VendorId &&
                productId == Cloud2WirelessHpProtocol.ProductId &&
                usagePage == Cloud2WirelessHpProtocol.TargetUsagePage &&
                usage == Cloud2WirelessHpProtocol.TargetUsage &&
                requiredReportId == Cloud2WirelessHpProtocol.ReportId &&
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
        public AudioDiagnosticStatus Check() => new("Equalizer APO", apoInstalled, apoInstalled ? @"C:\APO" : null, apoInstalled, apoInstalled, null, false, null, []);
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eqProfile, SpatialMode spatialMode = SpatialMode.Off, string? heSuViWavPath = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
