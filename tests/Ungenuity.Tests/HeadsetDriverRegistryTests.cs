using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;

namespace Ungenuity.Tests;

public sealed class HeadsetDriverRegistryTests
{
    [Fact]
    public void CreateDefault_RegistersHyperXCloud3Wired()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();

        Assert.True(registry.IsSupported(Cloud3WiredPacketBuilder.VendorId, Cloud3WiredPacketBuilder.ProductId));
        Assert.True(registry.TryGetDescriptor(0x03F0, 0x089D, out var descriptor));
        Assert.NotNull(descriptor);
        Assert.Equal(Cloud3WiredDriver.DefaultDisplayName, descriptor.ModelName);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            descriptor.Capabilities);

        Assert.True(registry.TryCreateDriver(0x03F0, 0x089D, out var driver));
        var wiredDriver = Assert.IsType<Cloud3WiredDriver>(driver);
        Assert.IsAssignableFrom<IHeadsetDriver>(wiredDriver);
        Assert.IsAssignableFrom<ISidetoneControl>(wiredDriver);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            wiredDriver.Capabilities);
    }

    [Fact]
    public void UnregisteredDevice_ReturnsFalseAndThrowsOnCreate()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();

        Assert.False(registry.IsSupported(0x03F0, 0x9999));
        Assert.False(registry.TryGetDescriptor(0x03F0, 0x9999, out var descriptor));
        Assert.Null(descriptor);
        Assert.False(registry.TryCreateDriver(0x03F0, 0x9999, out var driver));
        Assert.Null(driver);

        Assert.Throws<NotSupportedException>(() => registry.CreateDriver(0x03F0, 0x9999));
    }

    [Fact]
    public void Register_SupportsAddingFutureModelsWithoutAffectingExisting()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();
        const ushort mockWirelessPid = 0x0999;

        registry.Register(
            0x03F0,
            mockWirelessPid,
            "HyperX Cloud III Wireless (Mock)",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus,
            static () => new StubDriver());

        Assert.True(registry.IsSupported(0x03F0, 0x089D));
        Assert.True(registry.IsSupported(0x03F0, mockWirelessPid));

        var wirelessDriver = registry.CreateDriver(0x03F0, mockWirelessPid);
        Assert.IsType<StubDriver>(wirelessDriver);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus,
            wirelessDriver.Capabilities);
    }

    [Fact]
    public void FindSupportedDescriptors_FiltersUnknownAndDeduplicatesRepeatedInterfaces()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();

        var matches = registry.FindSupportedDescriptors(
        [
            (0x1234, 0x5678),
            (0x03F0, 0x089D),
            (0x03F0, 0x089D),
            (0x03F0, 0x089D),
        ]);

        var single = Assert.Single(matches);
        Assert.Equal(0x03F0, single.VendorId);
        Assert.Equal(0x089D, single.ProductId);
    }

    [Fact]
    public void CreateDefault_RegistersAllFiveCloud3PidsWithDeterministicPriority()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();

        ushort[] allPids = [0x089D, 0x03CC, 0x0ACE, 0x05B7, 0x0C9D, 0x0FCC, 0x06BE, 0x02CC];
        foreach (ushort pid in allPids)
        {
            Assert.True(registry.IsSupported(0x03F0, pid), $"PID 0x{pid:X4} should be registered.");
        }

        // Verify exact driver types and Experimental flags
        foreach (ushort wiredPid in new ushort[] { 0x089D, 0x03CC, 0x0ACE })
        {
            var wired = Assert.IsType<Cloud3WiredDriver>(registry.CreateDriver(0x03F0, wiredPid));
            Assert.False(wired.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
            Assert.Equal(wiredPid, wired.ProductId);
            Assert.Equal(HeadsetAudioTarget.Cloud3Wired, wired.AudioTarget);
        }

        foreach (ushort wirelessPid in new ushort[] { 0x05B7, 0x0C9D, 0x0FCC })
        {
            Assert.True(registry.TryGetDescriptor(0x03F0, wirelessPid, out var wirelessDesc));
            Assert.NotNull(wirelessDesc);
            Assert.True(wirelessDesc.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));

            var wireless = Assert.IsType<Cloud3WirelessDriver>(registry.CreateDriver(0x03F0, wirelessPid));
            Assert.False(wireless.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
            Assert.True(wireless.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
            Assert.Equal(wirelessPid, wireless.ProductId);
            Assert.Equal(HeadsetAudioTarget.Cloud3Wireless, wireless.AudioTarget);
        }

        foreach (ushort sPid in new ushort[] { 0x06BE, 0x02CC })
        {
            Assert.True(registry.TryGetDescriptor(0x03F0, sPid, out var sDesc));
            Assert.NotNull(sDesc);
            Assert.True(sDesc.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));

            var sWireless = Assert.IsType<Cloud3SWirelessDriver>(registry.CreateDriver(0x03F0, sPid));
            Assert.False(sWireless.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
            Assert.True(sWireless.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
            Assert.Equal(HeadsetAudioTarget.Cloud3SWireless, sWireless.AudioTarget);
        }

        // Priority ordering: Wired (0x089D / 0x03CC / 0x0ACE) > Cloud III S (0x06BE / 0x02CC) > Cloud III Wireless (0x05B7 / 0x0C9D / 0x0FCC)
        var orderedWhenAllDetected = registry.FindSupportedDescriptors(
        [
            (0x03F0, 0x0FCC),
            (0x03F0, 0x0C9D),
            (0x03F0, 0x05B7),
            (0x03F0, 0x02CC),
            (0x03F0, 0x06BE),
            (0x03F0, 0x0ACE),
            (0x03F0, 0x03CC),
            (0x03F0, 0x089D),
        ]);

        Assert.Equal(
            [0x089D, 0x03CC, 0x0ACE, 0x06BE, 0x02CC, 0x05B7, 0x0C9D, 0x0FCC],
            orderedWhenAllDetected.Select(d => d.ProductId).ToArray());
    }

    [Fact]
    public void CreateDefault_InjectsTraceLoggerIntoCloud3WiredAndWirelessPids()
    {
        var traceLogger = new Ungenuity.Hardware.Hid.Diagnostics.FileHidTraceLogger(
            Path.Combine(Path.GetTempPath(), $"ungenuity-reg-trace-{Guid.NewGuid():N}.log"),
            enabled: false);
        var registry = HeadsetDriverRegistry.CreateDefault(traceLogger);

        foreach (ushort wiredPid in new ushort[] { 0x089D, 0x03CC, 0x0ACE })
        {
            var wiredDriver = Assert.IsType<Cloud3WiredDriver>(registry.CreateDriver(0x03F0, wiredPid));
            Assert.Same(traceLogger, wiredDriver.TraceLogger);
        }

        foreach (ushort wirelessPid in new ushort[] { 0x05B7, 0x0C9D, 0x0FCC })
        {
            var wirelessDriver = Assert.IsType<Cloud3WirelessDriver>(registry.CreateDriver(0x03F0, wirelessPid));
            Assert.Same(traceLogger, wirelessDriver.TraceLogger);
        }
    }

    [Fact]
    public void CreateDefault_RegistersCloud2WirelessKingstonWithPriorityAndTraceLogger()
    {
        var traceLogger = new Ungenuity.Hardware.Hid.Diagnostics.FileHidTraceLogger(
            Path.Combine(Path.GetTempPath(), $"ungenuity-k2w-trace-{Guid.NewGuid():N}.log"),
            enabled: false);
        var registry = HeadsetDriverRegistry.CreateDefault(traceLogger);

        Assert.True(registry.IsSupported(Cloud2WirelessKingstonProtocol.VendorId, Cloud2WirelessKingstonProtocol.ProductId));
        Assert.True(registry.TryGetDescriptor(0x0951, 0x1718, out var descriptor));
        Assert.NotNull(descriptor);
        Assert.Equal(Cloud2WirelessKingstonDriver.DefaultDisplayName, descriptor.ModelName);
        Assert.Equal(40, descriptor.Priority);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.HardwareMicMuteEvents |
            HeadsetCapabilities.HardwareSurroundStatus,
            descriptor.Capabilities);

        var driver = Assert.IsType<Cloud2WirelessKingstonDriver>(registry.CreateDriver(0x0951, 0x1718));
        Assert.Same(traceLogger, driver.TraceLogger);
        Assert.Equal(HeadsetAudioTarget.Cloud2WirelessKingston, driver.AudioTarget);
    }

    [Fact]
    public void CreateDefault_RegistersCloud2WirelessHpStrictlyWithoutSisterPidsOrCollisions()
    {
        var traceLogger = new Ungenuity.Hardware.Hid.Diagnostics.FileHidTraceLogger(
            Path.Combine(Path.GetTempPath(), $"ungenuity-hp2w-trace-{Guid.NewGuid():N}.log"),
            enabled: false);
        var registry = HeadsetDriverRegistry.CreateDefault(traceLogger);

        Assert.True(registry.IsSupported(Cloud2WirelessHpProtocol.VendorId, Cloud2WirelessHpProtocol.ProductId));
        Assert.False(registry.IsSupported(0x03F0, 0x0696)); // Unverified sister PID must NOT be registered

        Assert.True(registry.TryGetDescriptor(0x03F0, 0x018B, out var descriptor));
        Assert.NotNull(descriptor);
        Assert.Equal(Cloud2WirelessHpDriver.DefaultDisplayName, descriptor.ModelName);
        Assert.Equal(41, descriptor.Priority);
        Assert.Equal(
            HeadsetCapabilities.SidetoneToggle |
            HeadsetCapabilities.BatteryStatus |
            HeadsetCapabilities.AutoPowerOff |
            HeadsetCapabilities.HardwareMicMuteEvents |
            HeadsetCapabilities.BoomMicDetection,
            descriptor.Capabilities);

        var driver = Assert.IsType<Cloud2WirelessHpDriver>(registry.CreateDriver(0x03F0, 0x018B));
        Assert.Same(traceLogger, driver.TraceLogger);
        Assert.Equal(HeadsetAudioTarget.Cloud2WirelessHp, driver.AudioTarget);

        // Coexistence check alongside Kingston, Cloud Alpha, and Cloud III families
        var ordered = registry.FindSupportedDescriptors(
        [
            (0x03F0, 0x018B),
            (0x0951, 0x1718),
            (0x03F0, 0x098D),
            (0x03F0, 0x05B7),
            (0x03F0, 0x06BE),
            (0x03F0, 0x089D),
        ]);

        Assert.Equal(
            [(0x03F0, 0x089D), (0x03F0, 0x06BE), (0x03F0, 0x05B7), (0x03F0, 0x098D), (0x0951, 0x1718), (0x03F0, 0x018B)],
            ordered.Select(static d => (d.VendorId, d.ProductId)).ToArray());
    }

    [Fact]
    public async Task CreateDefault_EveryRegisteredDriverAudioTargetMatchesItsExactVidAndPids()
    {
        var registry = HeadsetDriverRegistry.CreateDefault();
        Assert.NotEmpty(registry.RegisteredDescriptors);

        foreach (HeadsetDriverDescriptor descriptor in registry.RegisteredDescriptors)
        {
            await using IHeadsetDriver driver = descriptor.Factory();
            HeadsetAudioTarget target = driver.AudioTarget;

            Assert.Equal(descriptor.VendorId, target.VendorId);
            Assert.Contains(descriptor.ProductId, target.ProductIds);
            Assert.True(
                target.MatchesUsbDevice(descriptor.VendorId, descriptor.ProductId),
                $"AudioTarget for '{descriptor.ModelName}' must match VID 0x{descriptor.VendorId:X4} PID 0x{descriptor.ProductId:X4}.");
        }

        Assert.Equal(0x03F0, HeadsetAudioTarget.Cloud3Wired.VendorId);
        Assert.Equal([0x089D, 0x03CC, 0x0ACE], HeadsetAudioTarget.Cloud3Wired.ProductIds);
        Assert.Equal(0x03F0, HeadsetAudioTarget.Cloud3Wireless.VendorId);
        Assert.Equal([0x05B7, 0x0C9D, 0x0FCC], HeadsetAudioTarget.Cloud3Wireless.ProductIds);
        Assert.Equal(0x03F0, HeadsetAudioTarget.Cloud3SWireless.VendorId);
        Assert.Equal([0x06BE, 0x02CC], HeadsetAudioTarget.Cloud3SWireless.ProductIds);
        Assert.Equal(0x03F0, HeadsetAudioTarget.CloudAlphaWireless.VendorId);
        Assert.Equal([0x098D], HeadsetAudioTarget.CloudAlphaWireless.ProductIds);
        Assert.Equal(0x0951, HeadsetAudioTarget.Cloud2WirelessKingston.VendorId);
        Assert.Equal([0x1718], HeadsetAudioTarget.Cloud2WirelessKingston.ProductIds);
        Assert.Equal(0x03F0, HeadsetAudioTarget.Cloud2WirelessHp.VendorId);
        Assert.Equal([0x018B], HeadsetAudioTarget.Cloud2WirelessHp.ProductIds);
    }

    private sealed class StubDriver : IHeadsetDriver
    {
        public string DisplayName => "HyperX Cloud III Wireless (Mock)";
        public HeadsetCapabilities Capabilities =>
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Disconnected;
        public bool IsConnected => false;
        public event EventHandler<bool>? ConnectionChanged
        {
            add { }
            remove { }
        }
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged
        {
            add { }
            remove { }
        }

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
