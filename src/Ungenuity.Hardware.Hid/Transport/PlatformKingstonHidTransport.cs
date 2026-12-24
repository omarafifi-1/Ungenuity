using System.Diagnostics.CodeAnalysis;
using System.Runtime.Versioning;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;
using Ungenuity.Hardware.Hid.Protocols;

namespace Ungenuity.Hardware.Hid.Transport;

/// <summary>
/// Cross-platform transport for the Kingston HyperX Cloud II Wireless (0x0951:0x1718).
/// Uses HidSharp solely for enumeration/hot-plug on Windows and opens the device path directly
/// with overlapped Win32 HID I/O; falls back to HidSharp HidStream on non-Windows platforms.
/// </summary>
internal sealed class PlatformKingstonHidTransport : IKingstonHidTransport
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
        foreach (HidDevice candidate in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            expectedInputLength,
            expectedOutputLength,
            expectedFeatureLength,
            requiredOutputReportId))
        {
            string devicePath = candidate.DevicePath ?? string.Empty;
            if (string.IsNullOrEmpty(devicePath))
            {
                continue;
            }

            if (OperatingSystem.IsWindows())
            {
                SafeFileHandle handle = Win32OverlappedHidInterop.OpenDeviceHandle(devicePath, out _);
                if (!handle.IsInvalid)
                {
                    device = new Win32KingstonHidDevice(
                        devicePath,
                        expectedInputLength,
                        expectedOutputLength,
                        handle);
                    return true;
                }

                handle.Dispose();
                continue;
            }

            try
            {
                if (candidate.TryOpen(out HidStream? hidStream) && hidStream is not null)
                {
                    try
                    {
                        hidStream.ReadTimeout = DefaultReadTimeoutMs;
                        hidStream.WriteTimeout = DefaultWriteTimeoutMs;
                    }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                    {
                        // Ignore streams that do not support timeout configuration.
                    }

                    device = new HidSharpKingstonHidDevice(
                        devicePath,
                        expectedInputLength,
                        expectedOutputLength,
                        hidStream);
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Continue scanning if another matching endpoint exists or access was denied.
            }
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
        string? devicePath = null)
    {
        foreach (HidDevice candidate in FindMatchingDevices(
            vendorId,
            productId,
            usagePage,
            usage,
            expectedInputLength,
            expectedOutputLength,
            expectedFeatureLength,
            requiredOutputReportId))
        {
            if (string.IsNullOrEmpty(devicePath) ||
                string.Equals(candidate.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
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
        int expectedInputLength,
        int expectedOutputLength,
        int expectedFeatureLength,
        byte requiredOutputReportId)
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

        foreach (HidDevice candidate in candidates)
        {
            if (MatchesControlInterface(
                candidate,
                usagePage,
                usage,
                expectedInputLength,
                expectedOutputLength,
                expectedFeatureLength,
                requiredOutputReportId))
            {
                yield return candidate;
            }
        }
    }

    private static bool MatchesControlInterface(
        HidDevice device,
        ushort usagePage,
        ushort usage,
        int expectedInputLength,
        int expectedOutputLength,
        int expectedFeatureLength,
        byte requiredOutputReportId)
    {
        try
        {
            if (device.GetMaxInputReportLength() != expectedInputLength ||
                device.GetMaxOutputReportLength() != expectedOutputLength ||
                device.GetMaxFeatureReportLength() != expectedFeatureLength)
            {
                return false;
            }

            ReportDescriptor? descriptor = device.GetReportDescriptor();
            if (descriptor is null)
            {
                return false;
            }

            bool hasOutputReport = descriptor.OutputReports.Any(r => r.ReportID == requiredOutputReportId);
            bool hasInputReport = descriptor.InputReports.Any(r =>
                r.ReportID == requiredOutputReportId ||
                r.ReportID == Cloud2WirelessKingstonProtocol.InputReportIdEvent);

            if (!hasOutputReport || !hasInputReport)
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

    [SupportedOSPlatform("windows")]
    private sealed class Win32KingstonHidDevice(
        string devicePath,
        int inputReportLength,
        int outputReportLength,
        SafeFileHandle handle) : IKingstonHidDevice
    {
        private readonly Lock _handleGate = new();
        private bool _disposed;

        public string DevicePath => devicePath;

        public int InputReportLength => inputReportLength;

        public int OutputReportLength => outputReportLength;

        public bool RequiresPreReadBeforeWrite => true;

        public KingstonReadResult ReadSlice(byte[] buffer, int timeoutMs)
        {
            lock (_handleGate)
            {
                if (_disposed || handle.IsInvalid || handle.IsClosed)
                {
                    return new KingstonReadResult(
                        KingstonReadStatus.Error,
                        Win32Error: Win32OverlappedHidInterop.ErrorOperationAborted);
                }
            }

            return Win32OverlappedHidInterop.TryReadOverlapped(handle, buffer, timeoutMs);
        }

        public bool TryPreReadInputReport(byte reportId, out byte[]? report, out int win32Error)
        {
            lock (_handleGate)
            {
                if (_disposed || handle.IsInvalid || handle.IsClosed)
                {
                    report = null;
                    win32Error = Win32OverlappedHidInterop.ErrorOperationAborted;
                    return false;
                }
            }

            bool ok = Win32OverlappedHidInterop.TryGetInputReport(
                handle,
                reportId,
                InputReportLength,
                out byte[] readBuffer,
                out win32Error);
            report = ok ? readBuffer : null;
            return ok;
        }

        public KingstonWriteResult WriteOutputReport(byte[] report)
        {
            lock (_handleGate)
            {
                if (_disposed || handle.IsInvalid || handle.IsClosed)
                {
                    return new KingstonWriteResult(
                        KingstonWriteStatus.FatalError,
                        Win32Error: Win32OverlappedHidInterop.ErrorOperationAborted);
                }
            }

            if (Win32OverlappedHidInterop.TrySetOutputReport(handle, report, out int win32Error))
            {
                return new KingstonWriteResult(KingstonWriteStatus.Succeeded);
            }

            return win32Error == Win32OverlappedHidInterop.ErrorGenFailure
                ? new KingstonWriteResult(KingstonWriteStatus.GenFailure, Win32Error: win32Error)
                : new KingstonWriteResult(KingstonWriteStatus.FatalError, Win32Error: win32Error);
        }

        public void CancelPendingRead()
        {
            lock (_handleGate)
            {
                if (!_disposed && !handle.IsInvalid && !handle.IsClosed)
                {
                    Win32OverlappedHidInterop.CancelPendingIo(handle);
                }
            }
        }

        public void Dispose()
        {
            lock (_handleGate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                handle.Dispose();
            }
        }
    }

    private sealed class HidSharpKingstonHidDevice(
        string devicePath,
        int inputReportLength,
        int outputReportLength,
        HidStream stream) : IKingstonHidDevice
    {
        public string DevicePath => devicePath;

        public int InputReportLength => inputReportLength;

        public int OutputReportLength => outputReportLength;

        public bool RequiresPreReadBeforeWrite => false;

        public KingstonReadResult ReadSlice(byte[] buffer, int timeoutMs)
        {
            try
            {
                stream.ReadTimeout = Math.Max(1, timeoutMs);
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
            {
                // Ignore streams that do not support dynamic timeout updates.
            }

            try
            {
                int bytesRead = stream.Read(buffer, 0, buffer.Length);
                if (bytesRead <= 0)
                {
                    return new KingstonReadResult(
                        KingstonReadStatus.Error,
                        Error: new IOException("HID stream reached end-of-stream."));
                }

                return new KingstonReadResult(KingstonReadStatus.Completed, BytesRead: bytesRead);
            }
            catch (TimeoutException)
            {
                return new KingstonReadResult(KingstonReadStatus.Timeout);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                return new KingstonReadResult(KingstonReadStatus.Error, Error: ex);
            }
        }

        public bool TryPreReadInputReport(byte reportId, out byte[]? report, out int win32Error)
        {
            report = null;
            win32Error = 0;
            return true;
        }

        public KingstonWriteResult WriteOutputReport(byte[] report)
        {
            try
            {
                stream.Write(report);
                return new KingstonWriteResult(KingstonWriteStatus.Succeeded);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                return new KingstonWriteResult(KingstonWriteStatus.FatalError, Error: ex);
            }
        }

        public void CancelPendingRead()
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Ignore close races during shutdown.
            }
        }

        public void Dispose() => stream.Dispose();
    }
}
