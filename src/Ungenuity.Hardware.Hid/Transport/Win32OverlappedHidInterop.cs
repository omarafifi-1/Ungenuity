using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Ungenuity.Hardware.Hid.Transport;

[SupportedOSPlatform("windows")]
internal static class Win32OverlappedHidInterop
{
    internal const int ErrorGenFailure = 31;
    internal const int ErrorOperationAborted = 995;
    internal const int ErrorIoPending = 997;
    internal const int DefaultInputBufferCount = 64;

    private const uint GenericRead = 0x80000000u;
    private const uint GenericWrite = 0x40000000u;
    private const uint FileShareRead = 0x00000001u;
    private const uint FileShareWrite = 0x00000002u;
    private const uint OpenExisting = 3u;
    private const uint FileFlagOverlapped = 0x40000000u;

    private const uint WaitObject0 = 0x00000000u;
    private const uint WaitTimeout = 0x00000102u;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle CreateEventW(
        IntPtr lpEventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
        string? lpName);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        IntPtr lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern uint WaitForSingleObject(
        SafeWaitHandle hHandle,
        uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(
        SafeFileHandle hFile,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle hFile,
        IntPtr lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        [MarshalAs(UnmanagedType.Bool)] bool bWait);

    [DllImport("hid.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_SetNumInputBuffers(
        SafeFileHandle hidDeviceObject,
        int numberBuffers);

    [DllImport("hid.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetInputReport(
        SafeFileHandle hidDeviceObject,
        [In, Out] byte[] reportBuffer,
        int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_SetOutputReport(
        SafeFileHandle hidDeviceObject,
        [In] byte[] reportBuffer,
        int reportBufferLength);

    public static SafeFileHandle OpenDeviceHandle(string devicePath, out int win32Error)
    {
        SafeFileHandle handle = CreateFileW(
            devicePath,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileFlagOverlapped,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return handle;
        }

        // Best-effort input queue expansion; non-fatal if the driver rejects it.
        _ = HidD_SetNumInputBuffers(handle, DefaultInputBufferCount);
        win32Error = 0;
        return handle;
    }

    public static KingstonReadResult TryReadOverlapped(
        SafeFileHandle handle,
        byte[] buffer,
        int timeoutMs)
    {
        SafeWaitHandle evt = CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (evt.IsInvalid)
        {
            int createEvtErr = Marshal.GetLastWin32Error();
            evt.Dispose();
            return new KingstonReadResult(KingstonReadStatus.Error, Win32Error: createEvtErr);
        }

        bool evtRefAdded = false;
        GCHandle pinnedBuf = default;
        IntPtr pOverlapped = IntPtr.Zero;

        try
        {
            evt.DangerousAddRef(ref evtRefAdded);
            pinnedBuf = GCHandle.Alloc(buffer, GCHandleType.Pinned);

            int overlappedSize = Marshal.SizeOf<NativeOverlapped>();
            pOverlapped = Marshal.AllocHGlobal(overlappedSize);
            var overlapped = new NativeOverlapped
            {
                EventHandle = evt.DangerousGetHandle(),
            };
            Marshal.StructureToPtr(overlapped, pOverlapped, fDeleteOld: false);

            bool readImmediate = ReadFile(
                handle,
                pinnedBuf.AddrOfPinnedObject(),
                (uint)buffer.Length,
                IntPtr.Zero,
                pOverlapped);

            if (readImmediate)
            {
                if (GetOverlappedResult(handle, pOverlapped, out uint transferred, bWait: false))
                {
                    return new KingstonReadResult(KingstonReadStatus.Completed, BytesRead: (int)transferred);
                }

                return new KingstonReadResult(KingstonReadStatus.Error, Win32Error: Marshal.GetLastWin32Error());
            }

            int err = Marshal.GetLastWin32Error();
            if (err != ErrorIoPending)
            {
                return new KingstonReadResult(KingstonReadStatus.Error, Win32Error: err);
            }

            uint waitResult = WaitForSingleObject(evt, (uint)Math.Max(0, timeoutMs));
            if (waitResult == WaitObject0)
            {
                if (GetOverlappedResult(handle, pOverlapped, out uint transferred, bWait: false))
                {
                    return new KingstonReadResult(KingstonReadStatus.Completed, BytesRead: (int)transferred);
                }

                return new KingstonReadResult(KingstonReadStatus.Error, Win32Error: Marshal.GetLastWin32Error());
            }

            if (waitResult == WaitTimeout)
            {
                CancelIoEx(handle, pOverlapped);
                bool completedRace = GetOverlappedResult(handle, pOverlapped, out uint raceBytes, bWait: true);
                if (completedRace && raceBytes > 0)
                {
                    return new KingstonReadResult(KingstonReadStatus.Completed, BytesRead: (int)raceBytes);
                }

                return new KingstonReadResult(KingstonReadStatus.Timeout);
            }

            int waitErr = Marshal.GetLastWin32Error();
            CancelIoEx(handle, pOverlapped);
            GetOverlappedResult(handle, pOverlapped, out _, bWait: true);
            return new KingstonReadResult(KingstonReadStatus.Error, Win32Error: waitErr);
        }
        finally
        {
            if (pOverlapped != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pOverlapped);
            }

            if (pinnedBuf.IsAllocated)
            {
                pinnedBuf.Free();
            }

            if (evtRefAdded)
            {
                evt.DangerousRelease();
            }

            evt.Dispose();
        }
    }

    public static bool TryGetInputReport(
        SafeFileHandle handle,
        byte reportId,
        int reportLength,
        out byte[] report,
        out int win32Error)
    {
        report = new byte[reportLength];
        report[0] = reportId;

        if (HidD_GetInputReport(handle, report, report.Length))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    public static bool TrySetOutputReport(
        SafeFileHandle handle,
        byte[] report,
        out int win32Error)
    {
        if (HidD_SetOutputReport(handle, report, report.Length))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastWin32Error();
        return false;
    }

    public static void CancelPendingIo(SafeFileHandle handle)
    {
        if (!handle.IsInvalid && !handle.IsClosed)
        {
            _ = CancelIoEx(handle, IntPtr.Zero);
        }
    }

    public static string FormatWin32Error(int errorCode) =>
        $"Win32 Error 0x{errorCode:X8} ({errorCode}): {new Win32Exception(errorCode).Message}";
}
