using System.Diagnostics.CodeAnalysis;
using HidSharp;

namespace Ungenuity.Hardware.Hid.Transport;

/// <summary>
/// HidSharp-backed implementation of <see cref="IHidInterruptTransport"/> for interrupt Output/Input endpoints.
/// </summary>
internal sealed class HidSharpInterruptTransport : IHidInterruptTransport
{
    private const int DefaultReadTimeoutMs = 250;
    private const int DefaultWriteTimeoutMs = 2000;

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

    public bool TryOpenInterruptStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedInputReportLength,
        int expectedOutputReportLength,
        [NotNullWhen(true)] out IHidInterruptStream? stream)
    {
        foreach (var device in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            expectedInputReportLength,
            expectedOutputReportLength))
        {
            try
            {
                int maxIn = device.GetMaxInputReportLength();
                int maxOut = device.GetMaxOutputReportLength();
                if (device.TryOpen(out HidStream? hidStream) && hidStream is not null)
                {
                    try
                    {
                        hidStream.ReadTimeout = DefaultReadTimeoutMs;
                        hidStream.WriteTimeout = DefaultWriteTimeoutMs;
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                    {
                        // Some virtual/mock streams may not allow timeout configuration.
                    }

                    stream = new HidSharpInterruptStream(
                        device.DevicePath ?? string.Empty,
                        maxIn,
                        maxOut,
                        hidStream);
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

    public bool IsInterruptDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedInputReportLength,
        int expectedOutputReportLength,
        string? devicePath = null)
    {
        foreach (var device in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            expectedInputReportLength,
            expectedOutputReportLength))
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
        int expectedInputReportLength,
        int expectedOutputReportLength)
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
            if (MatchesEndpoint(device, usagePage, usage, expectedInputReportLength, expectedOutputReportLength))
            {
                yield return device;
            }
        }
    }

    private static bool MatchesEndpoint(
        HidDevice device,
        ushort usagePage,
        ushort usage,
        int expectedInputReportLength,
        int expectedOutputReportLength)
    {
        try
        {
            int maxIn = device.GetMaxInputReportLength();
            int maxOut = device.GetMaxOutputReportLength();

            if (maxIn < 1 || maxOut < 1)
            {
                return false;
            }

            if (expectedInputReportLength > 0 && maxIn != expectedInputReportLength)
            {
                return false;
            }

            if (expectedOutputReportLength > 0 && maxOut != expectedOutputReportLength)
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

    private sealed class HidSharpInterruptStream(
        string devicePath,
        int maxInputReportLength,
        int maxOutputReportLength,
        HidStream stream) : IHidInterruptStream
    {
        public string DevicePath => devicePath;

        public int MaxInputReportLength => maxInputReportLength;

        public int MaxOutputReportLength => maxOutputReportLength;

        public void Write(byte[] buffer) => stream.Write(buffer);

        public int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);

        public void Dispose() => stream.Dispose();
    }
}
