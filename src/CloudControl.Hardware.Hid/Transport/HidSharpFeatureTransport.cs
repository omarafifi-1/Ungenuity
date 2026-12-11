using System.Diagnostics.CodeAnalysis;
using HidSharp;

namespace CloudControl.Hardware.Hid.Transport;

/// <summary>
/// HidSharp-backed implementation of <see cref="IHidFeatureTransport"/> for feature-report endpoints.
/// </summary>
internal sealed class HidSharpFeatureTransport : IHidFeatureTransport
{
    private readonly Lock _eventGate = new();
    private EventHandler? _devicesChanged;
    private EventHandler<DeviceListChangedEventArgs>? _deviceListChangedHandler;

    public event EventHandler? DevicesChanged
    {
        add
        {
            lock (_eventGate)
            {
                _devicesChanged += value;
                if (_deviceListChangedHandler is null && _devicesChanged is not null)
                {
                    _deviceListChangedHandler = OnDeviceListChanged;
                    DeviceList.Local.Changed += _deviceListChangedHandler;
                }
            }
        }
        remove
        {
            lock (_eventGate)
            {
                _devicesChanged -= value;
                if (_devicesChanged is null && _deviceListChangedHandler is not null)
                {
                    DeviceList.Local.Changed -= _deviceListChangedHandler;
                    _deviceListChangedHandler = null;
                }
            }
        }
    }

    public bool TryOpenFeatureStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength,
        [NotNullWhen(true)] out IHidFeatureStream? stream)
    {
        foreach (var device in FindMatchingDevices(vendorId, productId, usagePage, usage, expectedFeatureReportLength))
        {
            try
            {
                if (device.TryOpen(out HidStream? hidStream) && hidStream is not null)
                {
                    try
                    {
                        hidStream.ReadTimeout = 2000;
                        hidStream.WriteTimeout = 2000;
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                    {
                        // Some virtual/mock streams may not allow timeout configuration.
                    }

                    stream = new HidSharpFeatureStream(device.DevicePath ?? string.Empty, hidStream);
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Continue scanning if another matching endpoint exists or access was denied.
            }
        }

        stream = null;
        return false;
    }

    public bool IsDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength,
        string? devicePath = null)
    {
        foreach (var device in FindMatchingDevices(vendorId, productId, usagePage, usage, expectedFeatureReportLength))
        {
            if (string.IsNullOrEmpty(devicePath) ||
                string.Equals(device.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<HidDevice> FindMatchingDevices(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength)
    {
        IEnumerable<HidDevice> candidates;
        try
        {
            candidates = DeviceList.Local.GetHidDevices(vendorID: vendorId, productID: productId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            yield break;
        }

        foreach (var device in candidates)
        {
            if (MatchesEndpoint(device, usagePage, usage, expectedFeatureReportLength))
            {
                yield return device;
            }
        }
    }

    private static bool MatchesEndpoint(
        HidDevice device,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength)
    {
        try
        {
            if (device.GetMaxFeatureReportLength() != expectedFeatureReportLength)
            {
                return false;
            }

            var descriptor = device.GetReportDescriptor();
            if (descriptor is null)
            {
                return false;
            }

            foreach (var item in descriptor.DeviceItems)
            {
                foreach (uint raw in item.Usages.GetAllValues())
                {
                    var itemUsagePage = (ushort)(raw >> 16);
                    var itemUsage = (ushort)(raw & 0xFFFF);
                    if (itemUsagePage == usagePage && itemUsage == usage)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }

        return false;
    }

    private void OnDeviceListChanged(object? sender, DeviceListChangedEventArgs e)
    {
        EventHandler? handler;
        lock (_eventGate)
        {
            handler = _devicesChanged;
        }

        try
        {
            handler?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // Never allow subscriber exceptions to escape onto HidSharp's device watcher thread.
        }
    }

    private sealed class HidSharpFeatureStream(string devicePath, HidStream stream) : IHidFeatureStream
    {
        public string DevicePath => devicePath;

        public void SetFeature(byte[] buffer) => stream.SetFeature(buffer);

        public void GetFeature(byte[] buffer) => stream.GetFeature(buffer);

        public void Dispose() => stream.Dispose();
    }
}
