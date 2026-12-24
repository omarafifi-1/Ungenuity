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

        ushort[] allPids = [0x089D, 0x05B7, 0x0C9D, 0x06BE, 0x02CC];
        foreach (ushort pid in allPids)
        {
            Assert.True(registry.IsSupported(0x03F0, pid), $"PID 0x{pid:X4} should be registered.");
        }

        // Verify exact driver types and Experimental flags
        var wired = Assert.IsType<Cloud3WiredDriver>(registry.CreateDriver(0x03F0, 0x089D));
        Assert.False(wired.Capabilities.HasFlag(HeadsetCapabilities.Experimental));

        foreach (ushort wirelessPid in new ushort[] { 0x05B7, 0x0C9D })
        {
            Assert.True(registry.TryGetDescriptor(0x03F0, wirelessPid, out var wirelessDesc));
            Assert.NotNull(wirelessDesc);
            Assert.True(wirelessDesc.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));

            var wireless = Assert.IsType<Cloud3WirelessDriver>(registry.CreateDriver(0x03F0, wirelessPid));
            Assert.False(wireless.Capabilities.HasFlag(HeadsetCapabilities.Experimental));
            Assert.True(wireless.Capabilities.HasFlag(HeadsetCapabilities.SidetoneLevel));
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

        // Priority ordering: Wired (0x089D) > Cloud III S (0x06BE / 0x02CC) > Cloud III Wireless (0x05B7 / 0x0C9D)
        var orderedWhenAllDetected = registry.FindSupportedDescriptors(
        [
            (0x03F0, 0x0C9D),
            (0x03F0, 0x05B7),
            (0x03F0, 0x02CC),
            (0x03F0, 0x06BE),
            (0x03F0, 0x089D),
        ]);

        Assert.Equal(
            [0x089D, 0x06BE, 0x02CC, 0x05B7, 0x0C9D],
            orderedWhenAllDetected.Select(d => d.ProductId).ToArray());
    }

    [Fact]
    public void CreateDefault_InjectsTraceLoggerIntoCloud3WiredDriver()
    {
        var traceLogger = new Ungenuity.Hardware.Hid.Diagnostics.FileHidTraceLogger(
            Path.Combine(Path.GetTempPath(), $"ungenuity-reg-trace-{Guid.NewGuid():N}.log"),
            enabled: false);
        var registry = HeadsetDriverRegistry.CreateDefault(traceLogger);

        var wiredDriver = Assert.IsType<Cloud3WiredDriver>(registry.CreateDriver(0x03F0, 0x089D));
        Assert.Same(traceLogger, wiredDriver.TraceLogger);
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
