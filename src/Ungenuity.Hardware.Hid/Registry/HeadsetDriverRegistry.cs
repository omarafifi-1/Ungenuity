using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using HidSharp;

namespace Ungenuity.Hardware.Hid.Registry;

/// <summary>
/// Maps USB (VendorId, ProductId) pairs to headset driver descriptors and factories.
/// </summary>
public sealed class HeadsetDriverRegistry : IHeadsetDriverDiscovery
{
    private readonly ConcurrentDictionary<(ushort VendorId, ushort ProductId), HeadsetDriverDescriptor> _descriptors = new();

    public HeadsetDriverRegistry(bool registerDefaults = true, IHidTraceLogger? traceLogger = null)
    {
        if (registerDefaults)
        {
            Register(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductId,
                Cloud3WiredDriver.DefaultDisplayName,
                Cloud3WiredDriver.SupportedCapabilities,
                () => new Cloud3WiredDriver(Cloud3WiredPacketBuilder.ProductId, traceLogger),
                priority: 0);

            Register(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductIdRev2026,
                Cloud3WiredDriver.DefaultDisplayName,
                Cloud3WiredDriver.SupportedCapabilities,
                () => new Cloud3WiredDriver(Cloud3WiredPacketBuilder.ProductIdRev2026, traceLogger),
                priority: 1);

            Register(
                Cloud3WiredPacketBuilder.VendorId,
                Cloud3WiredPacketBuilder.ProductIdRevAlt,
                Cloud3WiredDriver.DefaultDisplayName,
                Cloud3WiredDriver.SupportedCapabilities,
                () => new Cloud3WiredDriver(Cloud3WiredPacketBuilder.ProductIdRevAlt, traceLogger),
                priority: 2);

            Register(
                Cloud3SWirelessPacketBuilder.VendorId,
                Cloud3SWirelessPacketBuilder.ProductIdRev1,
                Cloud3SWirelessDriver.DefaultDisplayName,
                Cloud3SWirelessDriver.SupportedCapabilities,
                () => new Cloud3SWirelessDriver(Cloud3SWirelessPacketBuilder.ProductIdRev1, traceLogger),
                priority: 10);

            Register(
                Cloud3SWirelessPacketBuilder.VendorId,
                Cloud3SWirelessPacketBuilder.ProductIdRev2,
                Cloud3SWirelessDriver.DefaultDisplayName,
                Cloud3SWirelessDriver.SupportedCapabilities,
                () => new Cloud3SWirelessDriver(Cloud3SWirelessPacketBuilder.ProductIdRev2, traceLogger),
                priority: 11);

            Register(
                Cloud3WirelessPacketBuilder.VendorId,
                Cloud3WirelessPacketBuilder.ProductIdPrimary,
                Cloud3WirelessDriver.DefaultDisplayName,
                Cloud3WirelessDriver.SupportedCapabilities,
                () => new Cloud3WirelessDriver(Cloud3WirelessPacketBuilder.ProductIdPrimary, traceLogger),
                priority: 20);

            Register(
                Cloud3WirelessPacketBuilder.VendorId,
                Cloud3WirelessPacketBuilder.ProductIdSecondary,
                Cloud3WirelessDriver.DefaultDisplayName,
                Cloud3WirelessDriver.SupportedCapabilities,
                () => new Cloud3WirelessDriver(Cloud3WirelessPacketBuilder.ProductIdSecondary, traceLogger),
                priority: 21);

            Register(
                Cloud3WirelessPacketBuilder.VendorId,
                Cloud3WirelessPacketBuilder.ProductIdTertiary,
                Cloud3WirelessDriver.DefaultDisplayName,
                Cloud3WirelessDriver.SupportedCapabilities,
                () => new Cloud3WirelessDriver(Cloud3WirelessPacketBuilder.ProductIdTertiary, traceLogger),
                priority: 22);

            Register(
                CloudAlphaWirelessProtocol.VendorId,
                CloudAlphaWirelessProtocol.ProductId,
                CloudAlphaWirelessDriver.DefaultDisplayName,
                CloudAlphaWirelessDriver.SupportedCapabilities,
                () => new CloudAlphaWirelessDriver(traceLogger),
                priority: 30);

            Register(
                Cloud2WirelessKingstonProtocol.VendorId,
                Cloud2WirelessKingstonProtocol.ProductId,
                Cloud2WirelessKingstonDriver.DefaultDisplayName,
                Cloud2WirelessKingstonDriver.SupportedCapabilities,
                () => new Cloud2WirelessKingstonDriver(traceLogger),
                priority: 40);

            Register(
                Cloud2WirelessHpProtocol.VendorId,
                Cloud2WirelessHpProtocol.ProductId,
                Cloud2WirelessHpDriver.DefaultDisplayName,
                Cloud2WirelessHpDriver.SupportedCapabilities,
                () => new Cloud2WirelessHpDriver(traceLogger),
                priority: 41);
        }
    }

    public static HeadsetDriverRegistry CreateDefault(IHidTraceLogger? traceLogger = null) =>
        new(registerDefaults: true, traceLogger: traceLogger);

    public IReadOnlyCollection<HeadsetDriverDescriptor> RegisteredDescriptors =>
        _descriptors.Values.ToArray();

    public void Register(HeadsetDriverDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.ModelName);
        ArgumentNullException.ThrowIfNull(descriptor.Factory);

        _descriptors[(descriptor.VendorId, descriptor.ProductId)] = descriptor;
    }

    public void Register(
        ushort vendorId,
        ushort productId,
        string modelName,
        HeadsetCapabilities capabilities,
        Func<IHeadsetDriver> factory,
        int priority = 100) =>
        Register(new HeadsetDriverDescriptor(vendorId, productId, modelName, capabilities, factory, priority));

    public bool IsSupported(ushort vendorId, ushort productId) =>
        _descriptors.ContainsKey((vendorId, productId));

    public bool TryGetDescriptor(
        ushort vendorId,
        ushort productId,
        [NotNullWhen(true)] out HeadsetDriverDescriptor? descriptor) =>
        _descriptors.TryGetValue((vendorId, productId), out descriptor);

    public bool TryCreateDriver(
        ushort vendorId,
        ushort productId,
        [NotNullWhen(true)] out IHeadsetDriver? driver)
    {
        if (_descriptors.TryGetValue((vendorId, productId), out var descriptor))
        {
            driver = descriptor.Factory() ?? throw new InvalidOperationException(
                $"Factory for {descriptor.ModelName} (VID 0x{vendorId:X4}, PID 0x{productId:X4}) returned null.");
            return true;
        }

        driver = null;
        return false;
    }

    public IHeadsetDriver CreateDriver(ushort vendorId, ushort productId)
    {
        if (TryCreateDriver(vendorId, productId, out var driver))
        {
            return driver;
        }

        throw new NotSupportedException(
            $"No headset driver is registered for VID 0x{vendorId:X4}, PID 0x{productId:X4}.");
    }

    public IReadOnlyList<HeadsetDriverDescriptor> FindSupportedDescriptors(
        IEnumerable<(ushort VendorId, ushort ProductId)> detectedDevices)
    {
        ArgumentNullException.ThrowIfNull(detectedDevices);

        var seen = new HashSet<(ushort VendorId, ushort ProductId)>();
        var matches = new List<(int Order, HeadsetDriverDescriptor Descriptor)>();
        int order = 0;

        foreach (var key in detectedDevices)
        {
            if (seen.Add(key) && _descriptors.TryGetValue(key, out var descriptor))
            {
                matches.Add((order++, descriptor));
            }
        }

        return matches
            .OrderBy(m => m.Descriptor.Priority)
            .ThenBy(m => m.Order)
            .Select(m => m.Descriptor)
            .ToArray();
    }

    public IReadOnlyList<HeadsetDriverDescriptor> DiscoverConnectedHeadsets()
    {
        var detected = new List<(ushort VendorId, ushort ProductId)>();

        foreach (var device in DeviceList.Local.GetHidDevices())
        {
            if (device.VendorID is >= 0 and <= ushort.MaxValue &&
                device.ProductID is >= 0 and <= ushort.MaxValue)
            {
                detected.Add(((ushort)device.VendorID, (ushort)device.ProductID));
            }
        }

        return FindSupportedDescriptors(detected);
    }

    public IHeadsetDriver? DiscoverPreferredDriver()
    {
        var preferred = DiscoverConnectedHeadsets().FirstOrDefault();
        return preferred is null ? null : CreateDriver(preferred.VendorId, preferred.ProductId);
    }
}
