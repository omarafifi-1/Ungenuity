using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Transport;

namespace Ungenuity.Tests;

public sealed class Cloud3WirelessDriverTests
{
    [Fact]
    public void DriverMetadata_AdvertisesVerifiedCapabilitiesAndAudioTarget()
    {
        var transport = new FakeInterruptTransport();
        var driver = new Cloud3WirelessDriver(
            transport,
            preferredProductId: Cloud3WirelessPacketBuilder.ProductIdPrimary,
            queryTimeout: TimeSpan.FromMilliseconds(100),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        Assert.Equal(Cloud3WirelessDriver.DefaultDisplayName, driver.DisplayName);
        Assert.Equal(HeadsetAudioTarget.Cloud3Wireless, driver.AudioTarget);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.SidetoneLevel |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.HardwareMicMuteEvents,
            driver.Capabilities);
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
        Assert.True(driver.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
        Assert.Equal(SidetoneGainRange.DiscreteSteps0To5, driver.SidetoneGainRange);
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.VoicePrompts));
        Assert.False(driver.Capabilities.HasFlag(HeadsetCapabilities.HardwareEq));
        Assert.IsAssignableFrom<IBatteryMonitor>(driver);
        Assert.IsAssignableFrom<ISidetoneControl>(driver);
        Assert.IsAssignableFrom<IAutoPowerOffControl>(driver);
        Assert.IsAssignableFrom<IHardwareMicMuteMonitor>(driver);
    }

    [Fact]
    public async Task ConnectAsync_WhenDongleOpenButHeadsetOffOrTimedOut_TransitionsCleanlyToStandby()
    {
        var stream = new FakeInterruptStream(maxIn: 62, maxOut: 62);
        stream.OnWriteAction = frame =>
        {
            if (frame[1] == Cloud3WirelessPacketBuilder.CommandGetWirelessStatus)
            {
                var reply = new byte[62];
                reply[0] = 0x66;
                reply[1] = 0x82;
                reply[2] = 0x00; // headset powered off
                stream.EnqueueInputReport(reply);
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(80),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);
        Assert.False(driver.IsConnected);

        // Also test initial query TimeoutException -> Standby (not Disconnected, no exception)
        var silentStream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        transport.CurrentStream = silentStream;
        await using var silentDriver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(50),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        await silentDriver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Standby, silentDriver.ConnectionState);
    }

    [Fact]
    public async Task QueriesAndSets_WorkAcross64ByteDongleAndNeverExpectAckOnSet()
    {
        var stream = new FakeInterruptStream(maxIn: 64, maxOut: 64);
        stream.OnWriteAction = frame =>
        {
            switch (frame[1])
            {
                case Cloud3WirelessPacketBuilder.CommandGetWirelessStatus:
                    stream.EnqueueInputReport([0x66, 0x82, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x66, 0x89, 0x01, 0x00, 74]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x66, 0x8A, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x66, 0x86, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetSidetoneToggle:
                    stream.EnqueueInputReport([0x66, 0x84, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume:
                    stream.EnqueueInputReport([0x66, 0x88, 0x03]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetAutoPowerOff:
                    stream.EnqueueInputReport([0x66, 0x85, 20]);
                    break;
                // SET commands intentionally emit ZERO replies!
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(200),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            sidetoneReadbackDelay: TimeSpan.Zero);

        await driver.ConnectAsync();

        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
        Assert.True(driver.IsConnected);
        Assert.Equal(74, await driver.GetBatteryPercentAsync());
        Assert.True(await driver.IsChargingAsync());
        Assert.True(driver.IsHardwareMicMuted);
        Assert.True(await driver.GetSidetoneEnabledAsync());
        Assert.Equal(60, await driver.GetSidetoneLevelAsync());
        Assert.Equal(20, await driver.GetAutoPowerOffMinutesAsync());

        // SET writes use SendAsync and succeed without waiting for ACK
        await driver.SetSidetoneEnabledAsync(true);
        await driver.SetSidetoneLevelAsync(80);
        await driver.SetAutoPowerOffMinutesAsync(30);
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        Assert.Contains(stream.SentReports, r => r.Length == 64 && r[0] == 0x66 && r[1] == 0x01 && r[2] == 0x01);
        Assert.Contains(stream.SentReports, r => r.Length == 64 && r[0] == 0x66 && r[1] == 0x05 && r[2] == 0x04);
        Assert.Contains(stream.SentReports, r => r.Length == 64 && r[0] == 0x66 && r[1] == 0x02 && r[2] == 30);
    }

    [Fact]
    public async Task SidetoneLevel_DoubleGetsFlushDongleCacheClamps0To5AndUpdatesCache()
    {
        int get0x88Count = 0;
        var stream = new FakeInterruptStream(maxIn: 62, maxOut: 62);
        stream.OnWriteAction = frame =>
        {
            switch (frame[1])
            {
                case Cloud3WirelessPacketBuilder.CommandGetWirelessStatus:
                    stream.EnqueueInputReport([0x66, 0x82, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x66, 0x89, 0x01, 0x00, 80]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x66, 0x8A, 0x00]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x66, 0x86, 0x00]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume:
                    get0x88Count++;
                    // ConnectAsync does 1st GET (0x00), then GetSidetoneLevelAsync does stale (0x01) + settled (0x04)
                    byte replyVal = get0x88Count switch
                    {
                        1 => 0x00,
                        2 => 0x01,
                        _ => 0x04,
                    };
                    stream.EnqueueInputReport([0x66, 0x88, replyVal]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(200),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            sidetoneReadbackDelay: TimeSpan.Zero);

        await driver.ConnectAsync();
        Assert.Equal(0, driver.CachedSidetoneLevelPercent);

        // Double-GET flushes stale 0x01 and returns settled 0x04 (80%)
        get0x88Count = 1;
        stream.SentReports.Clear();
        int level = await driver.GetSidetoneLevelAsync();
        Assert.Equal(80, level);
        Assert.Equal(80, driver.CachedSidetoneLevelPercent);
        Assert.Equal(2, stream.SentReports.Count(r => r[1] == Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume));

        // SET clamps to 0x00..0x05 and updates cached state
        stream.SentReports.Clear();
        await driver.SetSidetoneLevelAsync(-10);
        Assert.Equal([0x66, 0x05, 0x00], stream.SentReports.Last()[..3]);
        Assert.Equal(0, driver.CachedSidetoneLevelPercent);

        await driver.SetSidetoneLevelAsync(60);
        Assert.Equal([0x66, 0x05, 0x03], stream.SentReports.Last()[..3]);
        Assert.Equal(60, driver.CachedSidetoneLevelPercent);

        await driver.SetSidetoneLevelAsync(150);
        Assert.Equal([0x66, 0x05, 0x05], stream.SentReports.Last()[..3]);
        Assert.Equal(100, driver.CachedSidetoneLevelPercent);
    }

    [Fact]
    public async Task UnsolicitedAsyncEvents_UpdateStateAndDoNotCollideWithInFlightQueries()
    {
        var stream = new FakeInterruptStream(maxIn: 62, maxOut: 62);
        stream.OnWriteAction = frame =>
        {
            switch (frame[1])
            {
                case Cloud3WirelessPacketBuilder.CommandGetWirelessStatus:
                    stream.EnqueueInputReport([0x66, 0x82, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetBattery:
                    stream.EnqueueInputReport([0x66, 0x89, 0x01, 0x00, 90]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetCharging:
                    stream.EnqueueInputReport([0x66, 0x8A, 0x00]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x66, 0x86, 0x00]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetSidetoneToggle:
                    // Unsolicited battery and mic mute events arrive BEFORE query reply
                    stream.EnqueueInputReport([0x66, 0x0D, 0x01, 0x00, 63]);
                    stream.EnqueueInputReport([0x66, 0x0A, 0x01]);
                    stream.EnqueueInputReport([0x66, 0x84, 0x01]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(500),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        var batteryUpdated = new TaskCompletionSource<BatteryStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var muteUpdated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BatteryStatusChanged += (_, s) =>
        {
            if (s.Percent == 63)
            {
                batteryUpdated.TrySetResult(s);
            }
        };
        driver.HardwareMicMuteChanged += (_, m) =>
        {
            if (m)
            {
                muteUpdated.TrySetResult(m);
            }
        };

        await driver.ConnectAsync();

        bool sidetone = await driver.GetSidetoneEnabledAsync();
        Assert.True(sidetone);

        BatteryStatus status = await batteryUpdated.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(63, status.Percent);
        Assert.True(await muteUpdated.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // Unsolicited power-off event -> Standby
        var standbyTcs = new TaskCompletionSource<HeadsetConnectionState>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.ConnectionStateChanged += (_, st) =>
        {
            if (st == HeadsetConnectionState.Standby)
            {
                standbyTcs.TrySetResult(st);
            }
        };
        stream.EnqueueInputReport([0x66, 0x0B, 0x00]);
        Assert.Equal(HeadsetConnectionState.Standby, await standbyTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task DongleUnplugAndReplug_TransitionsDisconnectedThenRecovers()
    {
        var stream1 = new FakeInterruptStream(maxIn: 62, maxOut: 62)
        {
            OnWriteAction = frame =>
            {
                if (frame[1] == Cloud3WirelessPacketBuilder.CommandGetWirelessStatus)
                {
                    // handled below via queue
                }
            }
        };
        stream1.OnWriteAction = frame =>
        {
            if (frame[1] == Cloud3WirelessPacketBuilder.CommandGetWirelessStatus)
            {
                stream1.EnqueueInputReport([0x66, 0x82, 0x01]);
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream1, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(150),
            fallbackPollInterval: Timeout.InfiniteTimeSpan);

        var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int events = 0;
        driver.ConnectionStateChanged += (_, st) =>
        {
            events++;
            if (st == HeadsetConnectionState.Disconnected && events >= 2)
            {
                disconnectedTcs.TrySetResult(true);
            }
            else if (st == HeadsetConnectionState.Connected && events >= 3)
            {
                reconnectedTcs.TrySetResult(true);
            }
        };

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        transport.IsPresent = false;
        transport.CurrentStream = null;
        transport.RaiseDevicesChanged();
        await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(HeadsetConnectionState.Disconnected, driver.ConnectionState);

        var stream2 = new FakeInterruptStream(maxIn: 62, maxOut: 62);
        stream2.OnWriteAction = frame =>
        {
            if (frame[1] == Cloud3WirelessPacketBuilder.CommandGetWirelessStatus)
            {
                stream2.EnqueueInputReport([0x66, 0x82, 0x01]);
            }
        };
        transport.CurrentStream = stream2;
        transport.IsPresent = true;
        transport.RaiseDevicesChanged();

        await reconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);
    }

    [Fact]
    public async Task InBandStandbyToConnectedReconnect_RequeriesBatteryAndCharging_AndRecoversDischargingStatus()
    {
        var stream = new FakeInterruptStream(maxIn: 62, maxOut: 62);
        int postWakeBatteryQueries = 0;
        int postWakeChargingQueries = 0;
        bool postWake = false;

        stream.OnWriteAction = frame =>
        {
            switch (frame[1])
            {
                case Cloud3WirelessPacketBuilder.CommandGetWirelessStatus:
                    stream.EnqueueInputReport([0x66, 0x82, 0x01]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetBattery:
                    if (postWake)
                    {
                        Interlocked.Increment(ref postWakeBatteryQueries);
                    }
                    stream.EnqueueInputReport([0x66, 0x89, 0x01, 0x00, postWake ? (byte)51 : (byte)80]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetCharging:
                    if (postWake)
                    {
                        Interlocked.Increment(ref postWakeChargingQueries);
                    }
                    stream.EnqueueInputReport([0x66, 0x8A, 0x00]); // discharging
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetMicMute:
                    stream.EnqueueInputReport([0x66, 0x87, 0x00]);
                    break;
                case Cloud3WirelessPacketBuilder.CommandGetSidetoneVolume:
                    stream.EnqueueInputReport([0x66, 0x88, 0x03]);
                    break;
            }
        };

        var transport = new FakeInterruptTransport { CurrentStream = stream, IsPresent = true };
        await using var driver = new Cloud3WirelessDriver(
            transport,
            queryTimeout: TimeSpan.FromMilliseconds(300),
            fallbackPollInterval: Timeout.InfiniteTimeSpan,
            sidetoneReadbackDelay: TimeSpan.Zero,
            wakeRefreshDelay: TimeSpan.FromMilliseconds(30));

        await driver.ConnectAsync();
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        var standbyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wakeStatusTcs = new TaskCompletionSource<BatteryStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.ConnectionStateChanged += (_, state) =>
        {
            if (state == HeadsetConnectionState.Standby)
            {
                standbyTcs.TrySetResult(true);
            }
        };
        driver.BatteryStatusChanged += (_, status) =>
        {
            if (postWake && status.Percent == 51 && !status.IsCharging)
            {
                wakeStatusTcs.TrySetResult(status);
            }
        };

        // Unsolicited power-off / RF link drop -> Standby (dongle stays plugged in)
        stream.EnqueueInputReport([0x66, 0x0B, 0x00]);
        await standbyTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(HeadsetConnectionState.Standby, driver.ConnectionState);

        // Unsolicited link-up -> Connected
        postWake = true;
        stream.EnqueueInputReport([0x66, 0x0B, 0x01]);

        BatteryStatus recovered = await wakeStatusTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(51, recovered.Percent);
        Assert.False(recovered.IsCharging);
        Assert.Equal(HeadsetConnectionState.Connected, driver.ConnectionState);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while ((Volatile.Read(ref postWakeBatteryQueries) == 0 || Volatile.Read(ref postWakeChargingQueries) == 0) &&
               DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(Volatile.Read(ref postWakeBatteryQueries) >= 1, "Expected wake refresh to re-query battery.");
        Assert.True(Volatile.Read(ref postWakeChargingQueries) >= 1, "Expected wake refresh to re-query charging status.");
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

        public string DevicePath => @"\\?\hid#vid_03f0&pid_05b7&col01#fake";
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
