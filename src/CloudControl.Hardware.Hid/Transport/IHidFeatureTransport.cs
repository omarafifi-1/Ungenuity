using System.Diagnostics.CodeAnalysis;

namespace CloudControl.Hardware.Hid.Transport;

/// <summary>
/// Internal abstraction over an opened HID feature-report stream for deterministic testing.
/// </summary>
internal interface IHidFeatureStream : IDisposable
{
    string DevicePath { get; }

    void SetFeature(byte[] buffer);

    void GetFeature(byte[] buffer);
}

/// <summary>
/// Internal abstraction over HID device enumeration, matching, and change notifications.
/// </summary>
internal interface IHidFeatureTransport
{
    event EventHandler? DevicesChanged;

    bool TryOpenFeatureStream(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength,
        [NotNullWhen(true)] out IHidFeatureStream? stream);

    bool IsDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedFeatureReportLength,
        string? devicePath = null);
}
