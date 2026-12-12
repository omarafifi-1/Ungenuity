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
