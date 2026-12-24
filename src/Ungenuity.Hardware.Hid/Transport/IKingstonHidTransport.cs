using System.Diagnostics.CodeAnalysis;

namespace Ungenuity.Hardware.Hid.Transport;

internal enum KingstonReadStatus
{
    Completed,
    Timeout,
    Error,
}

internal readonly record struct KingstonReadResult(
    KingstonReadStatus Status,
    int BytesRead = 0,
    int Win32Error = 0,
    Exception? Error = null);

internal enum KingstonWriteStatus
{
    Succeeded,
    GenFailure,
    FatalError,
}

internal readonly record struct KingstonWriteResult(
    KingstonWriteStatus Status,
    int Win32Error = 0,
    Exception? Error = null);

/// <summary>
/// Thrown when the Kingston receiver rejects an outbound query with Win32 Error 31 (ERROR_GEN_FAILURE).
/// Treated as non-fatal for optional read queries so the HID handle stays alive.
/// </summary>
internal sealed class KingstonWriteRejectedException(int win32Error, string message) : Exception(message)
{
    public int Win32Error { get; } = win32Error;
}

internal interface IKingstonHidDevice : IDisposable
{
    string DevicePath { get; }

    int InputReportLength { get; }

    int OutputReportLength { get; }

    bool RequiresPreReadBeforeWrite { get; }

    KingstonReadResult ReadSlice(byte[] buffer, int timeoutMs);

    bool TryPreReadInputReport(byte reportId, out byte[]? report, out int win32Error);

    KingstonWriteResult WriteOutputReport(byte[] report);

    void CancelPendingRead();
}

internal interface IKingstonHidTransport
{
    event EventHandler? DevicesChanged;

    bool TryOpenDevice(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedInputLength,
        int expectedOutputLength,
        int expectedFeatureLength,
        byte requiredOutputReportId,
        [NotNullWhen(true)] out IKingstonHidDevice? device);

    bool IsDevicePresent(
        ushort vendorId,
        ushort productId,
        ushort usagePage,
        ushort usage,
        int expectedInputLength,
        int expectedOutputLength,
        int expectedFeatureLength,
        byte requiredOutputReportId,
        string? devicePath = null);
}
