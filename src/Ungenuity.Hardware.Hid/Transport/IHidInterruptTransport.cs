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
}
