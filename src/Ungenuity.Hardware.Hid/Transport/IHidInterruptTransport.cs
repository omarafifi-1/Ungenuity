using System.Diagnostics.CodeAnalysis;

namespace Ungenuity.Hardware.Hid.Transport;

/// <summary>
/// Internal abstraction over an opened HID interrupt-report stream (Write/Read) for deterministic testing.
/// </summary>
internal interface IHidInterruptStream : IDisposable
{
    string DevicePath { get; }

    int MaxInputReportLength { get; }

    int MaxOutputReportLength { get; }

    void Write(byte[] buffer);

    int Read(byte[] buffer, int offset, int count);
}

/// <summary>
/// Internal abstraction over HID interrupt endpoint enumeration, matching, and change notifications.
/// </summary>
internal interface IHidInterruptTransport
{
    event EventHandler? DevicesChanged;

    bool TryOpenInterruptStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId,
        [NotNullWhen(true)] out IHidInterruptStream? stream);

    bool IsInterruptDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int minimumInputReportLength,
        int minimumOutputReportLength,
        byte? requiredReportId,
        string? devicePath = null);

    bool TryOpenExactInterruptStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId,
        [NotNullWhen(true)] out IHidInterruptStream? stream)
    {
        if (TryOpenInterruptStream(
                vendorId,
                productId,
                usagePage,
                usage,
                exactInputReportLength,
                exactOutputReportLength,
                requiredReportId,
                out IHidInterruptStream? candidate))
        {
            if (candidate.MaxInputReportLength == exactInputReportLength &&
                candidate.MaxOutputReportLength == exactOutputReportLength)
            {
                stream = candidate;
                return true;
            }

            candidate.Dispose();
        }

        stream = null;
        return false;
    }

    bool IsExactInterruptDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int exactInputReportLength,
        int exactOutputReportLength,
        byte requiredReportId,
        string? devicePath = null) =>
        IsInterruptDevicePresent(
            vendorId,
            productId,
            usagePage,
            usage,
            exactInputReportLength,
            exactOutputReportLength,
            requiredReportId,
            devicePath);
}
