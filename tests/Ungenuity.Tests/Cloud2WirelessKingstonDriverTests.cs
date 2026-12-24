using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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

public sealed class Cloud2WirelessKingstonDriverTests
{
    // Exact v3 captured battery frame: 4098 mV (0x1002), 100% (0x64)
    private const string CapturedV3Battery100Hex =
        "0B 00 BB 02 00 10 02 64 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00";

    // Exact v1 unsolicited 0x0B & 0x0A frames
    private const string CapturedV1MicMuteOnHex = "0B 00 BB 08 01 01";
    private const string CapturedV1MicMuteOffHex = "0B 00 BB 08 00 01";
    private const string CapturedV1BitmaskMicMuteOnHex = "0A 00 00 03 02";
    private const string CapturedV1BitmaskClearHex = "0A 00 00 03 00";
    private const string CapturedV1BitmaskSidetoneOnHex = "0A 00 00 03 10";
    private const string CapturedV1SidetoneOnHex = "0B 00 BB 19 01 01";
    private const string CapturedV1SidetoneOffHex = "0B 00 BB 19 00 01";
    private const string CapturedV1BitmaskSurroundOnHex = "0A 00 02 03 00";
    private const string CapturedV1ChargingOnHex = "0B 00 BB 03 01";
    private const string CapturedV1ChargingOffHex = "0B 00 BB 03 00";
    private const string CapturedV1StandbyHex = "0B 00 BB 01 03";
    private const string CapturedV1WakeHex = "0B 00 BB 01 01";
    private const string CapturedV1PairingHex = "0B 00 BB 01 02";
    private const string CapturedV1ConnectedAltHex = "0B 00 BB 01 04";
    private const string CapturedV1ButtonPress04Hex = "0B 00 BB 04 00 00 00 01";
    private const string CapturedV1Unknown0CHex = "0B 00 BB 0C E5 01";
    private const string CapturedFirmwareVersionHex = "0B 00 BB 11 04 01 00 05";
    private const string CapturedAutoOff20Hex = "0B 00 BB 1A 14";
    private const string CapturedAutoOff0Hex = "0B 00 BB 1A 00";

    private static readonly byte[] ExpectedQueryPrefix =
    [
        0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68,
        0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB,
    ];

    private static readonly byte[] ExpectedDspStatusPrefix =
    [
        0x06, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x68,
        0x4A, 0x8E,
    ];

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x02)]
    [InlineData(0x03)]
    [InlineData(0x11)]
    [InlineData(0x1A)]
    public void QueryBuilders_ProduceExact62ByteZeroPaddedKingstonFrames(byte subcmd)
    {
        byte[] frame = subcmd switch
        {
            0x01 => Cloud2WirelessKingstonProtocol.BuildGetConnection(),
            0x02 => Cloud2WirelessKingstonProtocol.BuildGetBattery(),
            0x03 => Cloud2WirelessKingstonProtocol.BuildGetCharging(),
            0x11 => Cloud2WirelessKingstonProtocol.BuildGetFirmwareVersion(),
            0x1A => Cloud2WirelessKingstonProtocol.BuildGetAutoPowerOff(),
            _ => Cloud2WirelessKingstonProtocol.BuildQuery(subcmd),
        };

        Assert.Equal(62, frame.Length);
        Assert.Equal(ExpectedQueryPrefix, frame[..ExpectedQueryPrefix.Length]);
        Assert.Equal(subcmd, frame[ExpectedQueryPrefix.Length]);
        Assert.All(frame[(ExpectedQueryPrefix.Length + 1)..], static b => Assert.Equal(0x00, b));
    }

    [Fact]
    public void SetAndDspStatusBuilders_ProduceExact62ByteFrames()
    {
        byte[] sidetoneOn = Cloud2WirelessKingstonProtocol.BuildSetSidetoneEnabled(true);
        Assert.Equal(62, sidetoneOn.Length);
        Assert.Equal(ExpectedQueryPrefix, sidetoneOn[..15]);
        Assert.Equal(0x19, sidetoneOn[15]);
        Assert.Equal(0x01, sidetoneOn[16]);
        Assert.All(sidetoneOn[17..], static b => Assert.Equal(0x00, b));

        byte[] sidetoneOff = Cloud2WirelessKingstonProtocol.BuildSetSidetoneEnabled(false);
        Assert.Equal(62, sidetoneOff.Length);
        Assert.Equal(ExpectedQueryPrefix, sidetoneOff[..15]);
        Assert.Equal(0x19, sidetoneOff[15]);
        Assert.Equal(0x00, sidetoneOff[16]);
        Assert.All(sidetoneOff[17..], static b => Assert.Equal(0x00, b));

        byte[] autoOff0 = Cloud2WirelessKingstonProtocol.BuildSetAutoPowerOff(0);
        Assert.Equal(62, autoOff0.Length);
        Assert.Equal(ExpectedQueryPrefix, autoOff0[..15]);
        Assert.Equal(0x18, autoOff0[15]);
        Assert.Equal(0x00, autoOff0[16]);
        Assert.All(autoOff0[17..], static b => Assert.Equal(0x00, b));

        byte[] autoOff20 = Cloud2WirelessKingstonProtocol.BuildSetAutoPowerOff(20);
        Assert.Equal(62, autoOff20.Length);
        Assert.Equal(ExpectedQueryPrefix, autoOff20[..15]);
        Assert.Equal(0x18, autoOff20[15]);
        Assert.Equal(20, autoOff20[16]);
        Assert.All(autoOff20[17..], static b => Assert.Equal(0x00, b));

        byte[] dspStatus = Cloud2WirelessKingstonProtocol.BuildGetDspStatus();
        Assert.Equal(62, dspStatus.Length);
        Assert.Equal(ExpectedDspStatusPrefix, dspStatus[..ExpectedDspStatusPrefix.Length]);
        Assert.All(dspStatus[ExpectedDspStatusPrefix.Length..], static b => Assert.Equal(0x00, b));
    }

    [Fact]
    public void BatteryParser_ParsesExactV3Frame_AndRejectsAsleepOrOutOfRangeFrames()
    {
        byte[] v3Frame = ParseHexPadded62(CapturedV3Battery100Hex);
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(v3Frame, out var reading));
        Assert.Equal(4098, reading.VoltageMv);
        Assert.Equal(100, reading.Percent);
        Assert.False(Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(reading));

        byte[] sleepFrame = ParseHexPadded62("0B 00 BB 02 00 00 00 00");
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(sleepFrame, out _));
        Assert.True(Cloud2WirelessKingstonProtocol.IsInvalidOrAsleepBatteryReport(sleepFrame));
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseReport(sleepFrame, out _));

        byte[] over100Frame = ParseHexPadded62("0B 00 BB 02 00 10 02 65");
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(over100Frame, out _));
        Assert.False(Cloud2WirelessKingstonProtocol.IsInvalidOrAsleepBatteryReport(over100Frame));

        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBatteryReport([0x0B, 0x00, 0xBB, 0x02], out _));
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(ParseHexPadded62("0B 00 AA 02 00 10 02 64"), out _));
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(ParseHexPadded62("0B 00 BB 02 01 10 02 64"), out _));

        Assert.True(Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(3500, 0));
        Assert.True(Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(3650, 0));
        Assert.False(Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(3499, 0));
        Assert.False(Cloud2WirelessKingstonProtocol.IsTransientBootZeroPercent(4098, 100));
    }

    [Fact]
    public void ReportParser_ParsesAllV1UnsolicitedAndNewSpecFrames_AndIgnoresUnknown()
    {
        // BB 01 connection statuses: 0x01 & 0x04 connected, 0x02 pairing, 0x03 standby
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1WakeHex), out var parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Connection, parsed.Kind);
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Connected, parsed.ConnectionStatus);
        Assert.True(parsed.BoolValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1ConnectedAltHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Connection, parsed.Kind);
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Connected, parsed.ConnectionStatus);
        Assert.True(parsed.BoolValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1PairingHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Connection, parsed.Kind);
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Pairing, parsed.ConnectionStatus);
        Assert.False(parsed.BoolValue);
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseConnectionReport(ParseHexPadded62(CapturedV1PairingHex), out _));

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1StandbyHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Connection, parsed.Kind);
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonConnectionStatus.Standby, parsed.ConnectionStatus);
        Assert.False(parsed.BoolValue);

        Assert.False(Cloud2WirelessKingstonProtocol.TryParseConnectionStatus(ParseHexPadded62("0B 00 BB 01 05"), out _));

        // BB 03 charging states (0=unplugged, 1=charging, 2=full)
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1ChargingOffHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Charging, parsed.Kind);
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonChargingState.Unplugged, parsed.ChargingState);
        Assert.False(parsed.BoolValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1ChargingOnHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonChargingState.Charging, parsed.ChargingState);
        Assert.True(parsed.BoolValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62("0B 00 BB 03 02"), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonChargingState.FullyCharged, parsed.ChargingState);
        Assert.False(parsed.BoolValue);
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseChargingReport(ParseHexPadded62("0B 00 BB 03 03"), out _));

        // BB 08 RX-only mic mute
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1MicMuteOnHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.MicMute, parsed.Kind);
        Assert.True(parsed.BoolValue);
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1MicMuteOffHex), out parsed));
        Assert.False(parsed.BoolValue);

        // BB 19 sidetone
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1SidetoneOnHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.Sidetone, parsed.Kind);
        Assert.True(parsed.BoolValue);
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1SidetoneOffHex), out parsed));
        Assert.False(parsed.BoolValue);

        // BB 1A / BB 18 auto shut-off
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedAutoOff20Hex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.AutoPowerOff, parsed.Kind);
        Assert.Equal(20, parsed.IntValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedAutoOff0Hex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.AutoPowerOff, parsed.Kind);
        Assert.Equal(0, parsed.IntValue);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62("0B 00 BB 18 0A"), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.AutoPowerOff, parsed.Kind);
        Assert.Equal(10, parsed.IntValue);

        // BB 11 firmware version
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedFirmwareVersionHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.FirmwareVersion, parsed.Kind);
        Assert.Equal("4.1.0.5", parsed.FirmwareVersion);
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseFirmwareVersionReport([0x0B, 0x00, 0xBB, 0x11, 0x04, 0x01, 0x00], out _));

        // 0x0A bitmask transitions
        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1BitmaskClearHex), out parsed));
        Assert.Equal(Cloud2WirelessKingstonProtocol.KingstonReportKind.BitmaskStatus, parsed.Kind);
        Assert.False(parsed.Bitmask.Surround71Enabled);
        Assert.False(parsed.Bitmask.MicMuted);
        Assert.False(parsed.Bitmask.SidetoneEnabled);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1BitmaskMicMuteOnHex), out parsed));
        Assert.True(parsed.Bitmask.MicMuted);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1BitmaskSidetoneOnHex), out parsed));
        Assert.True(parsed.Bitmask.SidetoneEnabled);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1BitmaskSurroundOnHex), out parsed));
        Assert.True(parsed.Bitmask.Surround71Enabled);

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62("0A 00 02 03 12"), out parsed));
        Assert.True(parsed.Bitmask.Surround71Enabled);
        Assert.True(parsed.Bitmask.MicMuted);
        Assert.True(parsed.Bitmask.SidetoneEnabled);

        Assert.False(Cloud2WirelessKingstonProtocol.TryParseBitmaskStatusReport(ParseHexPadded62("0A 00 02 02 12"), out _));
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1ButtonPress04Hex), out _));
        Assert.False(Cloud2WirelessKingstonProtocol.TryParseReport(ParseHexPadded62(CapturedV1Unknown0CHex), out _));
    }

    [Fact]
    public void DriverCapabilitiesAndInterfaces_ExposeVerifiedControlsOnly()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();
        Assert.True(registry.IsSupported(Cloud2WirelessKingstonProtocol.VendorId, Cloud2WirelessKingstonProtocol.ProductId));
        Assert.True(registry.TryCreateDriver(0x0951, 0x1718, out var created));

        var driver = Assert.IsType<Cloud2WirelessKingstonDriver>(created);
        Assert.Equal(Cloud2WirelessKingstonDriver.DefaultDisplayName, driver.DisplayName);
        Assert.Equal(HeadsetAudioTarget.Cloud2WirelessKingston, driver.AudioTarget);
        Assert.Equal((ushort)0x0951, driver.VendorId);
        Assert.Equal((ushort)0x1718, driver.ProductId);

        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneToggle));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.BatteryStatus));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.AutoPowerOff));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareMicMuteEvents));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareSurroundStatus));

        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.VoicePrompts));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareEq));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.BoomMicDetection));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.Experimental));

        Assert.IsAssignableFrom<IHeadsetDriver>(driver);
        Assert.IsAssignableFrom<ISidetoneControl>(driver);
        Assert.IsAssignableFrom<IBatteryMonitor>(driver);
        Assert.IsAssignableFrom<IAutoPowerOffControl>(driver);
        Assert.IsAssignableFrom<IHardwareMicMuteMonitor>(driver);
        Assert.IsAssignableFrom<IHardwareSurroundMonitor>(driver);

        Assert.False(typeof(IVoicePromptControl).IsAssignableFrom(driver.GetType()));
        Assert.False(typeof(IHardwareEqControl).IsAssignableFrom(driver.GetType()));
        Assert.False(typeof(IBoomMicMonitor).IsAssignableFrom(driver.GetType()));
    }

    [Fact]
    public async Task StartupProbeOrder_IsStrictlyNonMutating_AndNeverSendsBB19OrBB08()
    {
        var traceLogger = new RecordingTraceLogger();
        var device = new FakeKingstonHidDevice(requiresPreRead: true)
        {
            AutoReply = req =>
            {
                if (IsDspStatusQuery(req))
                {
                    return ParseHexPadded62("0A 00 02 03 12");
                }

                return req[15] switch
                {
                    0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
                    0x03 => ParseHexPadded62(CapturedV1ChargingOffHex),
                    0x01 => ParseHexPadded62(CapturedV1ConnectedAltHex),
                    0x1A => ParseHexPadded62(CapturedAutoOff20Hex),
                    0x11 => ParseHexPadded62(CapturedFirmwareVersionHex),
                    _ => null,
                };
            },
        };

        var transport = new FakeKingstonTransport { CurrentDevice = device, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromMilliseconds(300),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Equal("4.1.0.5", driver.FirmwareVersion);
        Assert.Equal(20, driver.CachedAutoPowerOffMinutes);
        Assert.True(await driver.GetSidetoneEnabledAsync());
        Assert.True(driver.IsHardwareMicMuted);
        Assert.True(driver.IsHardwareSurroundEnabled);
        Assert.Equal(4098, driver.CachedBatteryVoltageMv);
        Assert.Equal(100, await driver.GetBatteryPercentAsync());

        // Exact startup query sequence: BB 02, BB 03, BB 01, BB 1A, BB 11, DSP (0xFF header)
        string[] tags = device.WrittenTags.Take(6).ToArray();
        Assert.Equal(["BB:02", "BB:03", "BB:01", "BB:1A", "BB:11", "DSP:FF"], tags);

        // NEVER send BB 19 or BB 08 during startup!
        Assert.DoesNotContain("BB:19", tags);
        Assert.DoesNotContain("BB:08", tags);
        Assert.DoesNotContain(device.WrittenTags, static t => t == "BB:08");

        Assert.Contains(traceLogger.InfoMessages, static m => m.Contains("4.1.0.5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SidetoneAndAutoShutOff_SendVerifiedCommands_AndReconcileReplies()
    {
        var traceLogger = new RecordingTraceLogger();
        var device = new FakeKingstonHidDevice(requiresPreRead: true);
        int hardwareAutoOff = 20;
        device.AutoReply = req =>
        {
            if (IsDspStatusQuery(req))
            {
                return ParseHexPadded62(CapturedV1BitmaskClearHex);
            }

            return req[15] switch
            {
                0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
                0x03 => ParseHexPadded62(CapturedV1ChargingOffHex),
                0x01 => ParseHexPadded62(CapturedV1WakeHex),
                0x1A => MakeAutoOffReply(hardwareAutoOff),
                0x18 => null,
                0x19 => MakeSidetoneReply(req[16] == 0x01),
                0x11 => ParseHexPadded62(CapturedFirmwareVersionHex),
                _ => null,
            };
        };

        var transport = new FakeKingstonTransport { CurrentDevice = device, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromMilliseconds(300),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        var sidetoneEvents = new ConcurrentQueue<bool>();
        driver.SidetoneEnabledChanged += (_, on) => sidetoneEvents.Enqueue(on);

        await driver.ConnectAsync();
        Assert.False(await driver.GetSidetoneEnabledAsync());
        Assert.Equal(20, await driver.GetAutoPowerOffMinutesAsync());

        // Sidetone SET ON / OFF
        await driver.SetSidetoneEnabledAsync(true);
        Assert.True(await driver.GetSidetoneEnabledAsync());
        Assert.Contains(device.WrittenFrames, r => r[15] == 0x19 && r[16] == 0x01);
        Assert.Contains(true, sidetoneEvents);

        await driver.SetSidetoneEnabledAsync(false);
        Assert.False(await driver.GetSidetoneEnabledAsync());
        Assert.Contains(device.WrittenFrames, r => r[15] == 0x19 && r[16] == 0x00);

        // Unsolicited 0x0A reconciles sidetone state
        device.EnqueueRead(ParseHexPadded62(CapturedV1BitmaskSidetoneOnHex));
        await WaitUntilAsync(async () => await driver.GetSidetoneEnabledAsync());

        // Sidetone gain level APIs remain unsupported
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.GetSidetoneLevelAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => driver.SetSidetoneLevelAsync(50));

        // Auto Shut-Off SET 0 (disabled) + verification via BB 1A
        hardwareAutoOff = 0;
        await driver.SetAutoPowerOffMinutesAsync(0);
        Assert.Contains(device.WrittenFrames, r => r[15] == 0x18 && r[16] == 0x00);
        Assert.Equal(0, driver.CachedAutoPowerOffMinutes);
        Assert.Equal(0, await driver.GetAutoPowerOffMinutesAsync());

        // Auto Shut-Off SET 30 with hardware clamping/reconciling to 10 on follow-up BB 1A
        hardwareAutoOff = 10;
        await driver.SetAutoPowerOffMinutesAsync(30);
        Assert.Contains(device.WrittenFrames, r => r[15] == 0x18 && r[16] == 30);
        Assert.Equal(10, driver.CachedAutoPowerOffMinutes);
    }

    [Fact]
    public async Task Session_SerializesAllIoOnSingleThread_EnforcesPreReadAndPacing_AndHandlesError31NonFatally()
    {
        var traceLogger = new RecordingTraceLogger();
        var fakeDevice = new FakeKingstonHidDevice(requiresPreRead: true);
        fakeDevice.WriteHandler = (req, index) =>
        {
            if (req[15] == Cloud2WirelessKingstonProtocol.SubcmdCharging)
            {
                return new KingstonWriteResult(KingstonWriteStatus.GenFailure, Win32Error: 31);
            }

            if (req[15] == Cloud2WirelessKingstonProtocol.SubcmdBattery)
            {
                return KingstonWriteResultWithReplies(
                    ParseHexPadded62(CapturedV1MicMuteOnHex),
                    ParseHexPadded62(CapturedV3Battery100Hex));
            }

            return new KingstonWriteResult(KingstonWriteStatus.Succeeded);
        };

        var unsolicited = new ConcurrentQueue<byte[]>();
        await using var session = new KingstonHidSession(
            fakeDevice,
            traceLogger,
            "Kingston Test",
            readSliceTimeout: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.FromMilliseconds(60));
        session.InputReportReceived += (_, pkt) => unsolicited.Enqueue(pkt.ToArray());

        byte[] batteryReply = await session.QueryAsync(
            Cloud2WirelessKingstonProtocol.BuildGetBattery(),
            static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(p.Span, Cloud2WirelessKingstonProtocol.SubcmdBattery),
            TimeSpan.FromMilliseconds(500),
            operationName: "Test.Battery");

        Assert.True(Cloud2WirelessKingstonProtocol.TryParseBatteryReport(batteryReply, out var battery));
        Assert.Equal(4098, battery.VoltageMv);
        Assert.Equal(100, battery.Percent);
        Assert.Contains(unsolicited, pkt => pkt[0] == 0x0B && pkt[3] == 0x08 && pkt[4] == 0x01);

        var sw = Stopwatch.StartNew();
        KingstonWriteRejectedException rejected = await Assert.ThrowsAsync<KingstonWriteRejectedException>(() =>
            session.QueryAsync(
                Cloud2WirelessKingstonProtocol.BuildGetCharging(),
                static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(p.Span, Cloud2WirelessKingstonProtocol.SubcmdCharging),
                TimeSpan.FromMilliseconds(500),
                operationName: "Test.Charging"));
        sw.Stop();
        Assert.Equal(31, rejected.Win32Error);
        Assert.True(sw.ElapsedMilliseconds >= 40, $"Expected write pacing delay, elapsed was {sw.ElapsedMilliseconds} ms.");

        // SendAsync (fire-and-forget write) also honors mandatory 0x06 pre-read
        await session.SendAsync(
            Cloud2WirelessKingstonProtocol.BuildSetSidetoneEnabled(true),
            operationName: "Test.SetSidetone");

        Assert.Single(fakeDevice.ManagedThreadIds);
        Assert.False(fakeDevice.HadConcurrentAccess);

        Assert.Equal(
            [
                "PreRead:06", "Write:02",
                "PreRead:06", "Write:03",
                "PreRead:06", "Write:19",
            ],
            fakeDevice.CallSequence.Where(s => s.StartsWith("PreRead:") || s.StartsWith("Write:")).ToArray());

        Assert.NotEmpty(traceLogger.TxFrames);
        Assert.NotEmpty(traceLogger.RxFrames);
        Assert.Contains(traceLogger.InfoMessages, m => m.Contains("ERROR_GEN_FAILURE", StringComparison.OrdinalIgnoreCase));

        // Non-Windows fallback mode skips 0x06 pre-read
        var linuxDevice = new FakeKingstonHidDevice(requiresPreRead: false)
        {
            AutoReply = req => req[15] == 0x02 ? ParseHexPadded62(CapturedV3Battery100Hex) : null,
        };
        await using var linuxSession = new KingstonHidSession(
            linuxDevice,
            readSliceTimeout: TimeSpan.FromMilliseconds(30),
            writePacingDelay: TimeSpan.Zero);

        _ = await linuxSession.QueryAsync(
            Cloud2WirelessKingstonProtocol.BuildGetBattery(),
            static p => Cloud2WirelessKingstonProtocol.IsSubcommandReportMatch(p.Span, 0x02),
            TimeSpan.FromMilliseconds(500));
        Assert.DoesNotContain(linuxDevice.CallSequence, s => s.StartsWith("PreRead:"));
        Assert.Contains(linuxDevice.CallSequence, s => s == "Write:02");

        KingstonWriteResult KingstonWriteResultWithReplies(params byte[][] replies)
        {
            foreach (byte[] reply in replies)
            {
                fakeDevice.EnqueueRead(reply);
            }

            return new KingstonWriteResult(KingstonWriteStatus.Succeeded);
        }
    }

    [Fact]
    public async Task Driver_HandlesError31_BootDebounce_ConnectionCodes_AndWakeRefresh()
    {
        var traceLogger = new RecordingTraceLogger();
        var device = new FakeKingstonHidDevice(requiresPreRead: true);
        device.AutoReply = req =>
        {
            if (IsDspStatusQuery(req))
            {
                return null;
            }

            return req[15] switch
            {
                0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
                _ => null,
            };
        };
        device.Error31Subcommands.Add(0x01);
        device.Error31Subcommands.Add(0x03);
        device.Error31Subcommands.Add(0x11);
        device.Error31Subcommands.Add(0x1A);

        var transport = new FakeKingstonTransport { CurrentDevice = device, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            traceLogger,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(60),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        var batteryLevels = new ConcurrentQueue<int>();
        var batteryStatuses = new ConcurrentQueue<BatteryStatus>();
        bool? lastMicMute = null;
        bool? lastSurround = null;
        driver.BatteryLevelChanged += (_, pct) => batteryLevels.Enqueue(pct);
        driver.BatteryStatusChanged += (_, s) => batteryStatuses.Enqueue(s);
        driver.HardwareMicMuteChanged += (_, m) => lastMicMute = m;
        driver.HardwareSurroundChanged += (_, s) => lastSurround = s;

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Equal(4098, driver.CachedBatteryVoltageMv);
        Assert.Equal(100, await driver.GetBatteryPercentAsync());

        // Transient 0% while voltage >= 3500 mV (3650 mV) is debounced
        device.EnqueueRead(ParseHexPadded62("0B 00 BB 02 00 0E 42 00"));
        device.EnqueueRead(ParseHexPadded62("0B 00 BB 02 00 0E 42 00"));
        await WaitUntilAsync(() => driver.CachedBatteryVoltageMv == 3650);
        Assert.Equal(100, await driver.GetBatteryPercentAsync());
        device.EnqueueRead(ParseHexPadded62("0B 00 BB 02 00 0F 8C 55"));
        await WaitUntilAsync(() => batteryLevels.Contains(85));

        // Genuine empty 0% with voltage < 3500 mV (3300 mV) accepted immediately
        device.EnqueueRead(ParseHexPadded62("0B 00 BB 02 00 0C E4 00"));
        await WaitUntilAsync(() => batteryLevels.Contains(0));

        // Unsolicited mic mute, surround, and charging
        device.EnqueueRead(ParseHexPadded62(CapturedV1MicMuteOnHex));
        await WaitUntilAsync(() => driver.IsHardwareMicMuted == true && lastMicMute == true);
        device.EnqueueRead(ParseHexPadded62(CapturedV1BitmaskSurroundOnHex));
        await WaitUntilAsync(() => driver.IsHardwareSurroundEnabled == true && lastSurround == true);
        device.EnqueueRead(ParseHexPadded62(CapturedV1ChargingOnHex));
        await WaitUntilAsync(() => driver.CachedIsCharging == true);
        Assert.Contains(batteryStatuses, s => s.IsCharging);

        // Pairing (0x02) -> logged & Standby
        device.EnqueueRead(ParseHexPadded62(CapturedV1PairingHex));
        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Standby);
        Assert.Contains(traceLogger.InfoMessages, static m => m.Contains("Pairing", StringComparison.OrdinalIgnoreCase));

        // Alternate connected code (0x04) wakes and triggers non-mutating refresh
        int writesBeforeWake = device.WrittenTags.Count;
        device.Error31Subcommands.Remove(0x03);
        device.AutoReply = req => req[15] switch
        {
            0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
            0x03 => ParseHexPadded62("0B 00 BB 03 02"),
            _ => null,
        };
        device.EnqueueRead(ParseHexPadded62(CapturedV1ConnectedAltHex));
        await WaitUntilAsync(() =>
            driver.ConnectionState == HeadsetConnectionState.Connected &&
            device.WrittenTags.Skip(writesBeforeWake).Contains("BB:02") &&
            device.WrittenTags.Skip(writesBeforeWake).Contains("BB:03") &&
            driver.CachedChargingState == Cloud2WirelessKingstonProtocol.KingstonChargingState.FullyCharged);

        Assert.DoesNotContain("BB:19", device.WrittenTags.Skip(writesBeforeWake));
        Assert.DoesNotContain("BB:08", device.WrittenTags.Skip(writesBeforeWake));
    }

    [Fact]
    public async Task Driver_HotPlugRemovalAndReattach_UpdatesConnectionState()
    {
        var device1 = new FakeKingstonHidDevice(requiresPreRead: true)
        {
            AutoReply = req => req[15] == 0x02 ? ParseHexPadded62(CapturedV3Battery100Hex) : null,
        };
        var transport = new FakeKingstonTransport { CurrentDevice = device1, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        transport.IsPresent = false;
        transport.CurrentDevice = null;
        transport.RaiseDevicesChanged();
        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Disconnected);
        Assert.True(device1.IsDisposed);

        var device2 = new FakeKingstonHidDevice(requiresPreRead: true)
        {
            AutoReply = req => req[15] == 0x02 ? ParseHexPadded62(CapturedV3Battery100Hex) : null,
        };
        transport.CurrentDevice = device2;
        transport.IsPresent = true;
        transport.RaiseDevicesChanged();
        await WaitUntilAsync(() => driver.ConnectionState == HeadsetConnectionState.Connected);
    }

    [Fact]
    public async Task MainViewModel_IntegratesInteractiveSidetoneAndAutoOff_WithReadOnlySurroundAndFirmware()
    {
        var device = new FakeKingstonHidDevice(requiresPreRead: true)
        {
            AutoReply = req =>
            {
                if (IsDspStatusQuery(req))
                {
                    return ParseHexPadded62("0A 00 02 03 12");
                }

                return req[15] switch
                {
                    0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
                    0x03 => ParseHexPadded62(CapturedV1ChargingOffHex),
                    0x01 => ParseHexPadded62(CapturedV1WakeHex),
                    0x1A => ParseHexPadded62(CapturedAutoOff20Hex),
                    0x11 => ParseHexPadded62(CapturedFirmwareVersionHex),
                    _ => null,
                };
            },
        };
        var transport = new FakeKingstonTransport { CurrentDevice = device, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        var endpoints = new StubAudioEndpoints();
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
        var spatialVm = new SpatialAudioViewModel(new StubFiles());
        var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, new StubTimer(), TimeSpan.Zero);
        var diagVm = new DeviceDiagnosticsViewModel(new StubPrereqs(), dsp, new StubShell(), applier, dispatcher, TimeSpan.Zero);

        using var mainVm = new MainViewModel(driver, new StubStore(), endpoints, applier, dispatcher, audioEq, spatialVm, micVm, diagVm);
        await mainVm.InitializeAsync();

        Assert.Equal("HyperX Cloud II Wireless", mainVm.DeviceDiagnostics.DeviceDisplayName);
        Assert.Equal("0951:1718", mainVm.DeviceDiagnostics.UsbVidPidDisplay);
        Assert.Equal("4.1.0.5", mainVm.DeviceDiagnostics.FirmwareVersion);
        Assert.Contains("Firmware: 4.1.0.5", mainVm.DeviceDiagnostics.BuildDiagnosticsReport(), StringComparison.Ordinal);
        Assert.Equal(HeadsetConnectionState.Connected, mainVm.DeviceDiagnostics.ConnectionState);
        Assert.Equal(100, mainVm.DeviceDiagnostics.BatteryPercent);

        // Interactive capabilities
        Assert.True(mainVm.DeviceDiagnostics.SupportsSidetoneToggle);
        Assert.False(mainVm.DeviceDiagnostics.SupportsSidetoneLevel);
        Assert.Equal("Toggle Only (On / Off)", mainVm.DeviceDiagnostics.SidetoneHardwareModeSummary);
        Assert.True(mainVm.DeviceDiagnostics.SupportsAutoPowerOff);
        Assert.Equal([0, 10, 20, 30], mainVm.DeviceDiagnostics.SupportedAutoPowerOffMinutes);
        Assert.Equal(20, mainVm.DeviceDiagnostics.AutoPowerOffMinutes);
        Assert.False(mainVm.DeviceDiagnostics.SupportsVoicePrompts);

        // Read-only indicators populated from DSP 0x0A status query
        Assert.True(mainVm.DeviceDiagnostics.SupportsHardwareSurroundStatus);
        Assert.True(mainVm.DeviceDiagnostics.IsHardwareSurroundOn);
        Assert.Equal("On", mainVm.DeviceDiagnostics.HardwareSurroundStatusLabel);
        Assert.Equal("On (Earcup Button)", mainVm.DeviceDiagnostics.HardwareSurroundPillLabel);
        Assert.True(mainVm.Microphone.IsHardwareMicMuted);

        // Toggling Sidetone and changing Auto Power-Off sends BB 19 and BB 18
        mainVm.DeviceDiagnostics.SidetoneEnabled = true;
        await WaitUntilAsync(() => device.WrittenFrames.Any(r => r[15] == 0x19 && r[16] == 0x01));

        mainVm.DeviceDiagnostics.AutoPowerOffMinutes = 0;
        await WaitUntilAsync(() => device.WrittenFrames.Any(r => r[15] == 0x18 && r[16] == 0x00));
    }

    [Fact]
    public async Task MainViewModel_Hardware71SurroundFrames_ToggleVisibilityAndOnOffStatusCleanly()
    {
        var device = new FakeKingstonHidDevice(requiresPreRead: true)
        {
            AutoReply = req =>
            {
                if (IsDspStatusQuery(req))
                {
                    return ParseHexPadded62(CapturedV1BitmaskClearHex); // 0A 00 00 03 (7.1 OFF)
                }

                return req[15] switch
                {
                    0x02 => ParseHexPadded62(CapturedV3Battery100Hex),
                    0x03 => ParseHexPadded62(CapturedV1ChargingOffHex),
                    0x01 => ParseHexPadded62(CapturedV1WakeHex),
                    0x1A => ParseHexPadded62(CapturedAutoOff20Hex),
                    0x11 => ParseHexPadded62("0B 00 BB 11 04 01 00 01"),
                    _ => null,
                };
            },
        };
        var transport = new FakeKingstonTransport { CurrentDevice = device, IsPresent = true };
        await using var driver = new Cloud2WirelessKingstonDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(250),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(40),
            writePacingDelay: TimeSpan.Zero,
            readSliceTimeout: TimeSpan.FromMilliseconds(25));

        var endpoints = new StubAudioEndpoints();
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
        var spatialVm = new SpatialAudioViewModel(new StubFiles());
        var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, new StubTimer(), TimeSpan.Zero);
        var diagVm = new DeviceDiagnosticsViewModel(new StubPrereqs(), dsp, new StubShell(), applier, dispatcher, TimeSpan.Zero);

        var changedProps = new ConcurrentQueue<string>();
        diagVm.PropertyChanged += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                changedProps.Enqueue(e.PropertyName);
            }
        };

        using var mainVm = new MainViewModel(driver, new StubStore(), endpoints, applier, dispatcher, audioEq, spatialVm, micVm, diagVm);
        await mainVm.InitializeAsync();

        Assert.True(mainVm.DeviceDiagnostics.SupportsHardwareSurroundStatus);
        Assert.Equal("4.1.0.1", mainVm.DeviceDiagnostics.FirmwareVersion);
        Assert.False(mainVm.DeviceDiagnostics.IsHardwareSurroundOn);
        Assert.Equal("Off", mainVm.DeviceDiagnostics.HardwareSurroundStatusLabel);
        Assert.Equal("Off (Earcup Button)", mainVm.DeviceDiagnostics.HardwareSurroundPillLabel);

        // Toggle 7.1 ON via exact captured live frame: 0A 00 02 03 ...
        changedProps.Clear();
        device.EnqueueRead(ParseHexPadded62(CapturedV1BitmaskSurroundOnHex));
        await WaitUntilAsync(() => mainVm.DeviceDiagnostics.IsHardwareSurroundEnabled == true);

        Assert.True(mainVm.DeviceDiagnostics.IsHardwareSurroundOn);
        Assert.Equal("On", mainVm.DeviceDiagnostics.HardwareSurroundStatusLabel);
        Assert.Equal("On (Earcup Button)", mainVm.DeviceDiagnostics.HardwareSurroundPillLabel);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.IsHardwareSurroundOn), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundStatusLabel), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundPillLabel), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundSummaryText), changedProps);

        // Toggle 7.1 back OFF via exact captured live frame: 0A 00 00 03 ...
        changedProps.Clear();
        device.EnqueueRead(ParseHexPadded62(CapturedV1BitmaskClearHex));
        await WaitUntilAsync(() => mainVm.DeviceDiagnostics.IsHardwareSurroundEnabled == false);

        Assert.False(mainVm.DeviceDiagnostics.IsHardwareSurroundOn);
        Assert.Equal("Off", mainVm.DeviceDiagnostics.HardwareSurroundStatusLabel);
        Assert.Equal("Off (Earcup Button)", mainVm.DeviceDiagnostics.HardwareSurroundPillLabel);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.IsHardwareSurroundOn), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundStatusLabel), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundPillLabel), changedProps);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.HardwareSurroundSummaryText), changedProps);

        // Other headsets without HardwareSurroundStatus keep the indicator hidden
        diagVm.UpdateDriverState(null);
        Assert.False(diagVm.SupportsHardwareSurroundStatus);
        Assert.False(diagVm.IsHardwareSurroundOn);
        Assert.Equal("--", diagVm.HardwareSurroundStatusLabel);
    }

    private static bool IsDspStatusQuery(byte[] report) =>
        report.Length >= ExpectedDspStatusPrefix.Length &&
        report.AsSpan(0, ExpectedDspStatusPrefix.Length).SequenceEqual(ExpectedDspStatusPrefix);

    private static byte[] MakeAutoOffReply(int minutes)
    {
        var frame = new byte[62];
        frame[0] = 0x0B;
        frame[2] = 0xBB;
        frame[3] = 0x1A;
        frame[4] = (byte)Math.Clamp(minutes, 0, byte.MaxValue);
        return frame;
    }

    private static byte[] MakeSidetoneReply(bool on)
    {
        var frame = new byte[62];
        frame[0] = 0x0B;
        frame[2] = 0xBB;
        frame[3] = 0x19;
        frame[4] = on ? (byte)0x01 : (byte)0x00;
        return frame;
    }

    private static byte[] ParseHexPadded62(string hex)
    {
        byte[] parsed = hex
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static s => Convert.ToByte(s, 16))
            .ToArray();

        if (parsed.Length == 62)
        {
            return parsed;
        }

        var frame = new byte[62];
        Array.Copy(parsed, frame, Math.Min(parsed.Length, 62));
        return frame;
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException($"Condition was not met within {timeoutMs} ms.");
            }

            await Task.Delay(10);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!await predicate())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException($"Condition was not met within {timeoutMs} ms.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeKingstonTransport : IKingstonHidTransport
    {
        public IKingstonHidDevice? CurrentDevice { get; set; }
        public bool IsPresent { get; set; } = true;
        public event EventHandler? DevicesChanged;

        public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);

        public bool TryOpenDevice(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int expectedInputLength,
            int expectedOutputLength,
            int expectedFeatureLength,
            byte requiredOutputReportId,
            [NotNullWhen(true)] out IKingstonHidDevice? device)
        {
            if (IsPresent &&
                vendorId == Cloud2WirelessKingstonProtocol.VendorId &&
                productId == Cloud2WirelessKingstonProtocol.ProductId &&
                usagePage == Cloud2WirelessKingstonProtocol.TargetUsagePage &&
                usage == Cloud2WirelessKingstonProtocol.TargetUsage &&
                expectedInputLength == 62 &&
                expectedOutputLength == 62 &&
                expectedFeatureLength == 0 &&
                requiredOutputReportId == 0x06 &&
                CurrentDevice is not null)
            {
                device = CurrentDevice;
                return true;
            }

            device = null;
            return false;
        }

        public bool IsDevicePresent(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int expectedInputLength,
            int expectedOutputLength,
            int expectedFeatureLength,
            byte requiredOutputReportId,
            string? devicePath = null) =>
            IsPresent && CurrentDevice is not null &&
            (string.IsNullOrEmpty(devicePath) || string.Equals(CurrentDevice.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeKingstonHidDevice(bool requiresPreRead) : IKingstonHidDevice
    {
        private readonly ConcurrentQueue<byte[]> _readQueue = new();
        private readonly ConcurrentQueue<int> _threadIds = new();
        private readonly ConcurrentQueue<string> _callSequence = new();
        private readonly ConcurrentQueue<byte[]> _writtenFrames = new();
        private readonly ConcurrentQueue<string> _writtenTags = new();
        private int _inOperation;
        private int _writeIndex;
        private int _hadConcurrentAccess;
        private int _disposed;

        public string DevicePath { get; } = @"\\?\hid#vid_0951&pid_1718#mock";
        public int InputReportLength => 62;
        public int OutputReportLength => 62;
        public bool RequiresPreReadBeforeWrite => requiresPreRead;
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public bool HadConcurrentAccess => Volatile.Read(ref _hadConcurrentAccess) != 0;
        public IReadOnlyCollection<int> ManagedThreadIds => _threadIds.Distinct().ToArray();
        public IReadOnlyList<string> CallSequence => _callSequence.ToArray();
        public IReadOnlyList<byte[]> WrittenFrames => _writtenFrames.ToArray();
        public IReadOnlyList<string> WrittenTags => _writtenTags.ToArray();
        public HashSet<byte> Error31Subcommands { get; } = [];
        public Func<byte[], byte[]?>? AutoReply { get; set; }
        public Func<byte[], int, KingstonWriteResult>? WriteHandler { get; set; }

        public void EnqueueRead(byte[] report) => _readQueue.Enqueue(report);

        public KingstonReadResult ReadSlice(byte[] buffer, int timeoutMs)
        {
            EnterOp();
            try
            {
                if (_readQueue.TryDequeue(out byte[]? report))
                {
                    int len = Math.Min(buffer.Length, report.Length);
                    Array.Copy(report, buffer, len);
                    return new KingstonReadResult(KingstonReadStatus.Completed, BytesRead: len);
                }

                Thread.Sleep(Math.Min(Math.Max(timeoutMs, 1), 15));
                return new KingstonReadResult(KingstonReadStatus.Timeout);
            }
            finally
            {
                ExitOp();
            }
        }

        public bool TryPreReadInputReport(byte reportId, out byte[]? report, out int win32Error)
        {
            EnterOp();
            try
            {
                _callSequence.Enqueue($"PreRead:{reportId:X2}");
                report = new byte[62];
                report[0] = reportId;
                win32Error = 0;
                return true;
            }
            finally
            {
                ExitOp();
            }
        }

        public KingstonWriteResult WriteOutputReport(byte[] report)
        {
            EnterOp();
            try
            {
                byte subcmd = report.Length > 15 ? report[15] : (byte)0;
                string tag = IsDspStatusQuery(report) ? "DSP:FF" : $"BB:{subcmd:X2}";
                _callSequence.Enqueue($"Write:{subcmd:X2}");
                _writtenFrames.Enqueue(report.ToArray());
                _writtenTags.Enqueue(tag);
                int idx = Interlocked.Increment(ref _writeIndex);

                if (WriteHandler is not null)
                {
                    return WriteHandler(report, idx);
                }

                if (!IsDspStatusQuery(report) && Error31Subcommands.Contains(subcmd))
                {
                    return new KingstonWriteResult(KingstonWriteStatus.GenFailure, Win32Error: 31);
                }

                byte[]? reply = AutoReply?.Invoke(report);
                if (reply is not null)
                {
                    _readQueue.Enqueue(reply);
                }

                return new KingstonWriteResult(KingstonWriteStatus.Succeeded);
            }
            finally
            {
                ExitOp();
            }
        }

        public void CancelPendingRead() { }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

        private void EnterOp()
        {
            _threadIds.Enqueue(Environment.CurrentManagedThreadId);
            if (Interlocked.Increment(ref _inOperation) > 1)
            {
                Interlocked.Exchange(ref _hadConcurrentAccess, 1);
            }
        }

        private void ExitOp() => Interlocked.Decrement(ref _inOperation);
    }

    private sealed class RecordingTraceLogger : IHidTraceLogger
    {
        public bool IsEnabled { get; set; } = true;
        public string LogFilePath => "memory://kingston-trace.log";
        public ConcurrentQueue<byte[]> TxFrames { get; } = new();
        public ConcurrentQueue<byte[]> RxFrames { get; } = new();
        public ConcurrentQueue<string> InfoMessages { get; } = new();

        public void LogTx(string deviceLabel, ReadOnlySpan<byte> report) => TxFrames.Enqueue(report.ToArray());
        public void LogRx(string deviceLabel, ReadOnlySpan<byte> report) => RxFrames.Enqueue(report.ToArray());
        public void LogTimeout(string deviceLabel, string operation, TimeSpan timeout) =>
            InfoMessages.Enqueue($"TIMEOUT {operation} ({timeout.TotalMilliseconds:F0} ms)");
        public void LogInfo(string deviceLabel, string message) => InfoMessages.Enqueue(message);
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

    private sealed class StubFiles : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> PickExecutableFileAsync(string executableFilterName, string? initialDirectory = null, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private sealed class StubShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrereqs : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(true, @"C:\APO", true, false, null, false, null, []);
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget target) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playback, AudioEndpointInfo? capture) { }
        public Task ApplyEqAsync(EqProfile eq, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eq, SpatialMode spatialMode = SpatialMode.Off, string? heSuViWavPath = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings mic, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void EnsureMasterConfigIncludes() { }
    }

    private sealed class StubSpatialService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget target) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playback) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>([]);
    }

    private sealed class StubAudioEndpoints : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget target) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(0.8f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public float GetPeakLevel(string id) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class StubStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles = [.. UserProfile.CreateDefaultProfiles()];
        private string? _activeId;

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserProfile>>([.. _profiles]);

        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_profiles.FirstOrDefault(p => p.Id == profileId));

        public Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default)
        {
            _profiles.RemoveAll(p => p.Id == profile.Id);
            _profiles.Add(profile);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default)
        {
            _profiles.RemoveAll(p => p.Id == profileId);
            return Task.CompletedTask;
        }

        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_activeId);

        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
        {
            _activeId = profileId;
            return Task.CompletedTask;
        }
    }
}
