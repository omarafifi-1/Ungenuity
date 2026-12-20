using System.Diagnostics.CodeAnalysis;
using HidSharp;
using HidSharp.Reports;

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
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId,
        [NotNullWhen(true)] out IHidInterruptStream? stream)
    {
        foreach (var device in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            minimumInputReportLength,
            minimumOutputReportLength,
            requiredReportId))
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
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId,
        string? devicePath = null)
    {
        foreach (var device in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            minimumInputReportLength,
            minimumOutputReportLength,
            requiredReportId))
        {
            if (string.IsNullOrEmpty(devicePath) ||
                string.Equals(device.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool TryOpenExactInterruptStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId,
        [NotNullWhen(true)] out IHidInterruptStream? stream)
    {
        foreach (var device in FindExactMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            exactInputReportLength,
            exactOutputReportLength,
            requiredReportId))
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
                // Continue scanning if another exact matching endpoint exists or access was denied.
            }
        }

        stream = null;
        return false;
    }

    public bool IsExactInterruptDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId,
        string? devicePath = null)
    {
        foreach (var device in FindExactMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            exactInputReportLength,
            exactOutputReportLength,
            requiredReportId))
        {
            if (string.IsNullOrEmpty(devicePath) ||
                string.Equals(device.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<HidDevice> FindExactMatchingDevices(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId)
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
            if (MatchesExactEndpoint(
                device,
                usagePage,
                usage,
                exactInputReportLength,
                exactOutputReportLength,
                requiredReportId))
            {
                yield return device;
            }
        }
    }

    private static bool MatchesExactEndpoint(
        HidDevice device,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId)
    {
        try
        {
            if (device.GetMaxInputReportLength() != exactInputReportLength ||
                device.GetMaxOutputReportLength() != exactOutputReportLength)
            {
                return false;
            }

            ReportDescriptor? descriptor = device.GetReportDescriptor();
            if (descriptor is null || !HasReportId(descriptor, requiredReportId))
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

    private static IEnumerable<HidDevice> FindMatchingDevices(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId)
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

        var ranked = new List<(int Rank, HidDevice Device)>();
        foreach (var device in candidates)
        {
            int rank = EvaluateEndpointRank(
                device,
                usagePage,
                usage,
                minimumInputReportLength,
                minimumOutputReportLength,
                requiredReportId);

            if (rank >= 0)
            {
                ranked.Add((rank, device));
            }
        }

        foreach (var entry in ranked.OrderBy(r => r.Rank))
        {
            yield return entry.Device;
        }
    }

    private static int EvaluateEndpointRank(
        HidDevice device,
        ushort usagePage,
        ushort usage,
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId)
    {
        try
        {
            int maxIn = device.GetMaxInputReportLength();
            int maxOut = device.GetMaxOutputReportLength();

            int minIn = Math.Max(1, minimumInputReportLength);
            int minOut = Math.Max(1, minimumOutputReportLength);
            if (maxIn < minIn || maxOut < minOut)
            {
                return -1;
            }

            ReportDescriptor? descriptor = device.GetReportDescriptor();
            if (descriptor is null)
            {
                return -1;
            }

            bool hasExactUsage = false;
            bool hasVendorUsage = false;
            foreach (var item in descriptor.DeviceItems)
            {
                foreach (uint raw in item.Usages.GetAllValues())
                {
                    var itemUsagePage = (ushort)(raw >> 16);
                    var itemUsage = (ushort)(raw & 0xFFFF);
                    if (itemUsagePage == usagePage && itemUsage == usage)
                    {
                        hasExactUsage = true;
                    }
                    else if (itemUsagePage >= 0xFF00 || itemUsagePage == 0x01C0)
                    {
                        hasVendorUsage = true;
                    }
                }
            }

            bool declaresRequiredReportId = requiredReportId.HasValue &&
                HasReportId(descriptor, requiredReportId.Value);

            if (hasExactUsage && declaresRequiredReportId)
            {
                return 0;
            }

            if (hasExactUsage)
            {
                return 1;
            }

            if (hasVendorUsage && declaresRequiredReportId)
            {
                return 2;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return -1;
        }

        return -1;
    }

    private static bool HasReportId(ReportDescriptor descriptor, byte reportId)
    {
        bool hasOutput = descriptor.OutputReports.Any(r => r.ReportID == reportId);
        if (hasOutput)
        {
            return true;
        }

        return descriptor.InputReports.Any(r => r.ReportID == reportId);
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
