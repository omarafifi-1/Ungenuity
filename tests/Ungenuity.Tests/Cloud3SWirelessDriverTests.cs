using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Tests;

public sealed class Cloud3SWirelessDriverTests
{
    [Fact]
    public void DriverMetadata_AdvertisesVerifiedCapabilitiesAndAudioTarget()
    {
        var transport = new FakeInterruptTransport();
        var driver = new Cloud3SWirelessDriver(
            transport,
            preferredProductId: Cloud3SWirelessPacketBuilder.ProductIdRev1,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        Assert.Equal(Cloud3SWirelessDriver.DefaultDisplayName, driver.DisplayName);
        Assert.Equal(HeadsetAudioTarget.Cloud3SWireless, driver.AudioTarget);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.SidetoneLevel |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.VoicePrompts |
            HeadsetCapabilities.HardwareEq |
            HeadsetCapabilities.HardwareMicMuteEvents,
            driver.Capabilities);
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
        Assert.Equal(SidetoneGainRange.Symmetric6Db, driver.SidetoneGainRange);
        Assert.IsAssignableFrom<ISidetoneControl>(driver);
        Assert.IsAssignableFrom<IHardwareEqControl>(driver);
        Assert.IsAssignableFrom<IVoicePromptControl>(driver);
    }

    [Fact]
    public async Task ConnectAsync_When0xFFSentinelOrTimeout_TransitionsCleanlyToStandby()
    {
        var sentinelStream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        sentinelStream.OnWriteAction = frame =>
        {
            if (frame[3] == 0x01 && frame[5] == Cloud3SWirelessPacketBuilder.CommandGetLink)
            {
                sentinelStream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0xFF]);
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = sentinelStream, IsPresent = true };
        await using var driver = new Cloud3SWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);
        Assert.False(driver.IsConnected);
    }

    [Fact]
    public async Task FullQueriesSetsAndHardwareEqLifecycle_BehaveCorrectlyWithSafeguards()
    {
        var stream = new FakeInterruptStream(maxIn: 65, maxOut: 65);
        stream.OnWriteAction = frame =>
        {
            if (frame[3] != Cloud3SWirelessPacketBuilder.RwGet)
            {
                return; // SET commands intentionally emit zero ACK replies
            }

            switch (frame[5])
            {
                case Cloud3SWirelessPacketBuilder.CommandGetLink:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0x02]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 91]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x48, 0x02]); // full
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x04, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetSidetone:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x16, 0x01]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0x00]); // 0 dB = 50%
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetAutoPowerOff:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x4B, 0x04, 0xB0]); // 20m
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetVoicePrompts:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x14, 0x01]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3SWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(200),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Equal(91, await driver.GetBatteryPercentAsync());
        Assert.False(await driver.IsChargingAsync());
        Assert.False(driver.IsHardwareMicMuted);
        Assert.True(await driver.GetSidetoneEnabledAsync());
        Assert.Equal(50, await driver.GetSidetoneLevelAsync());
        Assert.Equal(20, await driver.GetAutoPowerOffMinutesAsync());
        Assert.True(await driver.GetVoicePromptsEnabledAsync());

        // Safeguard #2: initially null so default profiles preserve existing onboard EQ
        Assert.Null(await driver.GetHardwareEqEnabledAsync());

        // SET writes via SendAsync without ACK
        await driver.SetSidetoneEnabledAsync(false);
        await driver.SetSidetoneLevelAsync(100);
        await driver.SetAutoPowerOffMinutesAsync(30);
        await driver.SetVoicePromptsEnabledAsync(false);

        Assert.Contains(stream.SentReports, r => r.Length == 65 && r[5] == 0x0D && r[6] == 0x00);
        Assert.Contains(stream.SentReports, r => r.Length == 65 && r[0] == 0x0C && r[1] == 0x02 && r[2] == 0x03 && r[3] == 0x00 && r[5] == 0x44 && r[6] == 0x06);
        Assert.Contains(stream.SentReports, r => r.Length == 65 && r[5] == 0x4A && r[6] == 0x07 && r[7] == 0x08);
        Assert.Contains(stream.SentReports, r => r.Length == 65 && r[5] == 0x0B && r[6] == 0x00);

        // Apply 10-band hardware EQ (clamped to ±8 dB, depop on band 9)
        stream.SentReports.Clear();
        var eq = new EqProfile(
            "Test",
            PreampDb: 0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select((f, idx) => new EqBand(f, idx == 0 ? 10.0 : -1.0)).ToArray());

        await driver.ApplyHardwareEqAsync(eq);
        Assert.True(await driver.GetHardwareEqEnabledAsync());
        Assert.Equal(10, stream.SentReports.Count);
        // Band 0 clamped to +8.0 dB = 0x0320, depop = 0
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x00, 0x03, 0x20, 0x00], stream.SentReports[0][..10]);
        // Band 9 = -1.0 dB = 0xFF9C, depop = 1
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x5F, 0x09, 0xFF, 0x9C, 0x01], stream.SentReports[9][..10]);

        // Disabling Hardware EQ explicitly writes 10 flat 0.0 dB packets
        stream.SentReports.Clear();
        await driver.SetHardwareEqEnabledAsync(false);
        Assert.False(await driver.GetHardwareEqEnabledAsync());
        Assert.Equal(10, stream.SentReports.Count);
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(0x5F, stream.SentReports[i][5]);
            Assert.Equal((byte)i, stream.SentReports[i][6]);
            Assert.Equal(0x00, stream.SentReports[i][7]);
            Assert.Equal(0x00, stream.SentReports[i][8]);
            Assert.Equal(i == 9 ? (byte)0x01 : (byte)0x00, stream.SentReports[i][9]);
        }
    }

    [Fact]
    public async Task UnsolicitedNotifications_Handle0x0DAnd0x05AndStandbyTransitionOn0xFFBattery()
    {
        var stream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        stream.OnWriteAction = frame =>
        {
            if (frame[3] != Cloud3SWirelessPacketBuilder.RwGet)
            {
                return;
            }

            switch (frame[5])
            {
                case Cloud3SWirelessPacketBuilder.CommandGetLink:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0x02]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 80]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x48, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x04, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetVoicePrompts:
                    // Interleaved 0x0D battery notification + 0x05 mute notification before reply
                    stream.EnqueueInputReport([0x0D, 0x02, 0x03, 0x00, 1, 72]);
                    stream.EnqueueInputReport([0x05, 0x02]);
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x14, 0x01]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3SWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(500),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        var batTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var muteTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BatteryLevelChanged += (_, lvl) =>
        {
            if (lvl == 72)
            {
                batTcs.TrySetResult(lvl);
            }
        };
        driver.HardwareMicMuteChanged += (_, muted) =>
        {
            if (muted)
            {
                muteTcs.TrySetResult(muted);
            }
        };

        await driver.ConnectAsync();

        bool vp = await driver.GetVoicePromptsEnabledAsync();
        Assert.True(vp);
        Assert.Equal(72, await batTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(await muteTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // Query returning 0xFF sentinel transitions cleanly to Standby
        stream.OnWriteAction = frame =>
        {
            if (frame[5] == Cloud3SWirelessPacketBuilder.CommandGetBattery)
            {
                stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 0xFF]);
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => driver.GetBatteryPercentAsync());
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);
    }

    [Fact]
    public async Task SidetoneLevel_MapsClampsCachesAndHandles0xFFAsMinus1DbWithoutStandbyTransition()
    {
        byte currentSidetoneRaw = 0xFF; // -1 dB (42%) — must NOT be mistaken for standby sentinel
        var stream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        stream.OnWriteAction = frame =>
        {
            if (frame[3] != Cloud3SWirelessPacketBuilder.RwGet)
            {
                return;
            }

            switch (frame[5])
            {
                case Cloud3SWirelessPacketBuilder.CommandGetLink:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0x02]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 85]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x48, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x04, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, currentSidetoneRaw]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3SWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(200),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        await driver.ConnectAsync();

        // Initial GET 0x45 populated cache with 0xFF -> -1 dB -> 42% and kept Connected state
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.Equal(42, driver.CachedSidetoneLevelPercent);
        Assert.Equal(42, await driver.GetSidetoneLevelAsync());
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        // Verify SET clamping and exact 0x0C framing
        stream.SentReports.Clear();
        await driver.SetSidetoneLevelAsync(-15);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0xFA], stream.SentReports.Last()[..7]);
        Assert.Equal(0, driver.CachedSidetoneLevelPercent);

        await driver.SetSidetoneLevelAsync(50);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0x00], stream.SentReports.Last()[..7]);
        Assert.Equal(50, driver.CachedSidetoneLevelPercent);

        await driver.SetSidetoneLevelAsync(150);
        Assert.Equal([0x0C, 0x02, 0x03, 0x00, 0x00, 0x44, 0x06], stream.SentReports.Last()[..7]);
        Assert.Equal(100, driver.CachedSidetoneLevelPercent);

        // Verify GET clamping across valid and out-of-range signed bytes
        currentSidetoneRaw = 0xFA; // -6 dB
        Assert.Equal(0, await driver.GetSidetoneLevelAsync());

        currentSidetoneRaw = 0x00; // 0 dB
        Assert.Equal(50, await driver.GetSidetoneLevelAsync());

        currentSidetoneRaw = 0x06; // +6 dB
        Assert.Equal(100, await driver.GetSidetoneLevelAsync());

        currentSidetoneRaw = 0xF6; // -10 dB -> clamped to 0%
        Assert.Equal(0, await driver.GetSidetoneLevelAsync());

        currentSidetoneRaw = 0x0A; // +10 dB -> clamped to 100%
        Assert.Equal(100, await driver.GetSidetoneLevelAsync());
    }

    [Fact]
    public async Task InBandBluetoothToAdapterReconnect_RequeriesBatteryAndCharging_AndRaisesBatteryStatusWhenDischarging()
    {
        var stream = new FakeInterruptStream(maxIn: 65, maxOut: 65);
        int batteryQueriesAfterStandby = 0;
        int chargingQueriesAfterStandby = 0;
        bool inPostStandbyPhase = false;
        int currentBattery = 80;
        byte currentCharging = 0x00;

        stream.OnWriteAction = frame =>
        {
            if (frame[3] != Cloud3SWirelessPacketBuilder.RwGet)
            {
                return;
            }

            switch (frame[5])
            {
                case Cloud3SWirelessPacketBuilder.CommandGetLink:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x02, 0x02]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetBattery:
                    if (inPostStandbyPhase)
                    {
                        Interlocked.Increment(ref batteryQueriesAfterStandby);
                    }
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, (byte)currentBattery]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetCharging:
                    if (inPostStandbyPhase)
                    {
                        Interlocked.Increment(ref chargingQueriesAfterStandby);
                    }
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x48, currentCharging]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x04, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0x00]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3SWirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(300),
            interWriteDelay: TimeSpan.Zero,
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(30));

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        var standbyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectBatteryStatusTcs = new TaskCompletionSource<BatteryStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        driver.ConnectionStateChanged += (_, state) =>
        {
            if (state == HeadsetConnectionState.Standby)
            {
                standbyTcs.TrySetResult(true);
            }
        };
        driver.BatteryStatusChanged += (_, status) =>
        {
            if (inPostStandbyPhase && status.Percent == 51 && !status.IsCharging)
            {
                reconnectBatteryStatusTcs.TrySetResult(status);
            }
        };

        // Transition explicitly to Standby via Battery 0xFF reply (dongle stays plugged in, RF link drops)
        inPostStandbyPhase = true;
        currentBattery = 51;
        currentCharging = 0x00; // discharging!

        stream.OnWriteAction = frame =>
        {
            if (frame[3] != Cloud3SWirelessPacketBuilder.RwGet)
            {
                return;
            }

            switch (frame[5])
            {
                case Cloud3SWirelessPacketBuilder.CommandGetBattery when !standbyTcs.Task.IsCompleted:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, 0xFF]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetBattery:
                    Interlocked.Increment(ref batteryQueriesAfterStandby);
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x06, (byte)currentBattery]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetCharging:
                    Interlocked.Increment(ref chargingQueriesAfterStandby);
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x48, currentCharging]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x04, 0x00]);
                    break;
                case Cloud3SWirelessPacketBuilder.CommandGetSidetoneLevel:
                    stream.EnqueueInputReport([0x0C, 0x02, 0x03, 0x01, 0x00, 0x45, 0x00]);
                    break;
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => driver.GetBatteryPercentAsync());
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);

        // Now simulate switching back to 2.4 GHz Adapter mode via unsolicited battery event (0x0D 0x02 0x03 0x00 0x01 51)
        stream.EnqueueInputReport([0x0D, 0x02, 0x03, 0x00, 0x01, 51]);

        BatteryStatus recoveredStatus = await reconnectBatteryStatusTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(51, recoveredStatus.Percent);
        Assert.False(recoveredStatus.IsCharging);
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        // Give debounced wake refresh a moment to complete both battery and charging queries
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while ((Volatile.Read(ref batteryQueriesAfterStandby) == 0 || Volatile.Read(ref chargingQueriesAfterStandby) == 0) &&
               DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(Volatile.Read(ref batteryQueriesAfterStandby) >= 1, "Expected wake refresh to re-query battery.");
        Assert.True(Volatile.Read(ref chargingQueriesAfterStandby) >= 1, "Expected wake refresh to re-query charging status.");
    }

    private sealed class FakeInterruptTransport : IHidInterruptTransport
    {
        public event EventHandler? DevicesChanged;
        public FakeInterruptStream? CurrentStream { get; set; }
        public bool IsPresent { get; set; }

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
            if (IsPresent && CurrentStream is not null)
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
            IsPresent && CurrentStream is not null;

        public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeInterruptStream(int maxIn, int maxOut) : IHidInterruptStream
    {
        private readonly BlockingCollection<Func<byte[], int>> _readQueue = new();
        private bool _disposed;

        public string DevicePath => @"\\?\hid#vid_03f0&pid_06be&mi_03&col05#fake";
        public int MaxInputReportLength => maxIn;
        public int MaxOutputReportLength => maxOut;
        public Action<byte[]>? OnWriteAction { get; set; }
        public List<byte[]> SentReports { get; } = [];

        public void EnqueueInputReport(byte[] payload)
        {
            if (_disposed)
            {
                return;
            }

            _readQueue.Add(buffer =>
            {
                Array.Clear(buffer, 0, buffer.Length);
                int count = Math.Min(payload.Length, buffer.Length);
                Array.Copy(payload, 0, buffer, 0, count);
                return buffer.Length;
            });
        }

        public void Write(byte[] buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var copy = (byte[])buffer.Clone();
            SentReports.Add(copy);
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
                if (_readQueue.TryTake(out var action, Timeout.Infinite))
                {
                    return action(buffer);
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
            _readQueue.CompleteAdding();
        }
    }
}
