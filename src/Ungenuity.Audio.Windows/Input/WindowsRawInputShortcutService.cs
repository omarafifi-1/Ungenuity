using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Audio.Windows.Input;

/// <summary>
/// Pure Win32 Raw Input global shortcut backend running on a dedicated message-only window thread.
/// Registers keyboard and mouse Raw Input devices strictly on demand when enabled.
/// </summary>
public sealed class WindowsRawInputShortcutService : IGlobalShortcutService, IAsyncDisposable
{
    private const uint WmInput = 0x00FF;
    private const uint WmApp = 0x8000;
    private const uint WmAppSyncRegistration = WmApp + 1;
    private const uint WmAppShutdown = WmApp + 2;

    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;

    private const ushort HidUsagePageGeneric = 0x0001;
    private const ushort HidUsageGenericMouse = 0x0002;
    private const ushort HidUsageGenericKeyboard = 0x0006;

    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly int RawInputHeaderSize = Marshal.SizeOf<RawInputHeader>();
    private static readonly int RawInputDeviceSize = Marshal.SizeOf<RawInputDevice>();
    private static readonly int RawKeyboardSize = Marshal.SizeOf<RawKeyboard>();
    private static readonly int RawMouseSize = Marshal.SizeOf<RawMouse>();

    private readonly RawInputShortcutStateMachine _stateMachine = new();
    private readonly Lock _lifecycleGate = new();
    private readonly Channel<ShortcutTriggeredEventArgs> _eventChannel =
        Channel.CreateUnbounded<ShortcutTriggeredEventArgs>(new UnboundedChannelOptions
        {
            SingleReader = true,
            AllowSynchronousContinuations = false,
        });
    private readonly WndProcDelegate _wndProcDelegate;

    private Thread? _messageThread;
    private Task? _eventDispatchTask;
    private ManualResetEventSlim? _windowReady;
    private IntPtr _hwnd;
    private string? _windowClassName;
    private IntPtr _moduleHandle;
    private bool _keyboardRegistered;
    private bool _mouseRegistered;
    private byte[] _rawInputBuffer = new byte[128];
    private int _disposedFlag;

    public WindowsRawInputShortcutService()
    {
        _wndProcDelegate = WindowProc;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool IsEnabled => _stateMachine.IsEnabled;

    public event EventHandler<ShortcutTriggeredEventArgs>? ShortcutTriggered;

    public void UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        if (Volatile.Read(ref _disposedFlag) != 0 || !OperatingSystem.IsWindows())
        {
            return;
        }

        StateMachineTransition transition = _stateMachine.UpdateConfiguration(enabled, bindings);
        EnqueueEvents(transition.Events);

        if (enabled)
        {
            EnsureStarted();
            RequestRegistrationSync();
        }
        else if (Volatile.Read(ref _hwnd) != IntPtr.Zero)
        {
            RequestRegistrationSync();
        }
    }

    public Task<ShortcutTrigger?> CaptureNextTriggerAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposedFlag) != 0 || !OperatingSystem.IsWindows() || !_stateMachine.IsEnabled)
        {
            return Task.FromResult<ShortcutTrigger?>(null);
        }

        EnsureStarted();

        (Task<ShortcutTrigger?> task, StateMachineTransition transition) =
            _stateMachine.BeginCapture(cancellationToken, RequestRegistrationSync);

        EnqueueEvents(transition.Events);
        if (transition.RegistrationChanged)
        {
            RequestRegistrationSync();
        }

        return task;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
        {
            return;
        }

        IReadOnlyList<ShortcutTriggeredEventArgs> releaseEvents = _stateMachine.DisposeAndReleaseHolds();
        EnqueueEvents(releaseEvents);

        Thread? threadToJoin;
        IntPtr hwnd;
        lock (_lifecycleGate)
        {
            threadToJoin = _messageThread;
            hwnd = _hwnd;
        }

        if (hwnd != IntPtr.Zero && OperatingSystem.IsWindows())
        {
            PostMessageW(hwnd, WmAppShutdown, IntPtr.Zero, IntPtr.Zero);
        }

        if (threadToJoin is not null && threadToJoin != Thread.CurrentThread)
        {
            threadToJoin.Join(TimeSpan.FromSeconds(2));
        }

        _eventChannel.Writer.TryComplete();

        Task? dispatchTask;
        lock (_lifecycleGate)
        {
            dispatchTask = _eventDispatchTask;
            _eventDispatchTask = null;
            _messageThread = null;
            _hwnd = IntPtr.Zero;
        }

        if (dispatchTask is not null)
        {
            try
            {
                await dispatchTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Bounded shutdown wait so exit cannot hang on a slow subscriber.
            }
            catch (Exception)
            {
                // Subscriber exceptions are isolated inside DrainEventsAsync.
            }
        }
    }

    private void EnsureStarted()
    {
        lock (_lifecycleGate)
        {
            if (_messageThread is not null || Volatile.Read(ref _disposedFlag) != 0)
            {
                return;
            }

            _eventDispatchTask = Task.Run(DrainEventsAsync);
            _windowReady = new ManualResetEventSlim(false);
            var thread = new Thread(MessageLoopThreadMain)
            {
                Name = "Ungenuity.RawInput",
                IsBackground = true,
            };

            _messageThread = thread;
            thread.Start();
            _windowReady.Wait(TimeSpan.FromSeconds(2));
            _windowReady.Dispose();
            _windowReady = null;
        }
    }

    private void RequestRegistrationSync()
    {
        IntPtr hwnd = Volatile.Read(ref _hwnd);
        if (hwnd != IntPtr.Zero && OperatingSystem.IsWindows())
        {
            PostMessageW(hwnd, WmAppSyncRegistration, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private void MessageLoopThreadMain()
    {
        try
        {
            _moduleHandle = GetModuleHandleW(null);
            _windowClassName = $"UngenuityRawInput_{Guid.NewGuid():N}";

            var wndClass = new WndClassExW
            {
                cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = _moduleHandle,
                lpszClassName = _windowClassName,
            };

            ushort atom = RegisterClassExW(ref wndClass);
            if (atom == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed for Raw Input window.");
            }

            IntPtr hwnd = CreateWindowExW(
                dwExStyle: 0,
                lpClassName: _windowClassName,
                lpWindowName: "UngenuityRawInputSink",
                dwStyle: 0,
                x: 0,
                y: 0,
                nWidth: 0,
                nHeight: 0,
                hWndParent: HwndMessage,
                hMenu: IntPtr.Zero,
                hInstance: _moduleHandle,
                lpParam: IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW failed for HWND_MESSAGE window.");
            }

            Volatile.Write(ref _hwnd, hwnd);
            SyncRawInputRegistrations(hwnd);
            _windowReady?.Set();

            while (GetMessageW(out Msg msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch
        {
            _windowReady?.Set();
        }
        finally
        {
            UnregisterAllRawInputDevices();

            IntPtr hwnd = Interlocked.Exchange(ref _hwnd, IntPtr.Zero);
            if (hwnd != IntPtr.Zero)
            {
                DestroyWindow(hwnd);
            }

            if (_windowClassName is not null)
            {
                UnregisterClassW(_windowClassName, _moduleHandle);
                _windowClassName = null;
            }
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WmInput:
                    HandleRawInputMessage(lParam);
                    return IntPtr.Zero;

                case WmAppSyncRegistration:
                    SyncRawInputRegistrations(hwnd);
                    return IntPtr.Zero;

                case WmAppShutdown:
                    UnregisterAllRawInputDevices();
                    DestroyWindow(hwnd);
                    Interlocked.Exchange(ref _hwnd, IntPtr.Zero);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }
        }
        catch
        {
            // Never allow managed exceptions to unwind across native Win32 callbacks.
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void SyncRawInputRegistrations(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        (bool wantKeyboard, bool wantMouse) = _stateMachine.GetDesiredRegistration();
        if (Volatile.Read(ref _disposedFlag) != 0)
        {
            wantKeyboard = false;
            wantMouse = false;
        }

        var updates = new List<RawInputDevice>(capacity: 2);

        if (wantKeyboard != _keyboardRegistered)
        {
            updates.Add(wantKeyboard
                ? new RawInputDevice
                {
                    usUsagePage = HidUsagePageGeneric,
                    usUsage = HidUsageGenericKeyboard,
                    dwFlags = RidevInputSink,
                    hwndTarget = hwnd,
                }
                : new RawInputDevice
                {
                    usUsagePage = HidUsagePageGeneric,
                    usUsage = HidUsageGenericKeyboard,
                    dwFlags = RidevRemove,
                    hwndTarget = IntPtr.Zero,
                });
        }

        if (wantMouse != _mouseRegistered)
        {
            updates.Add(wantMouse
                ? new RawInputDevice
                {
                    usUsagePage = HidUsagePageGeneric,
                    usUsage = HidUsageGenericMouse,
                    dwFlags = RidevInputSink,
                    hwndTarget = hwnd,
                }
                : new RawInputDevice
                {
                    usUsagePage = HidUsagePageGeneric,
                    usUsage = HidUsageGenericMouse,
                    dwFlags = RidevRemove,
                    hwndTarget = IntPtr.Zero,
                });
        }

        if (updates.Count == 0)
        {
            return;
        }

        RawInputDevice[] array = [.. updates];
        if (RegisterRawInputDevices(array, (uint)array.Length, (uint)RawInputDeviceSize))
        {
            _keyboardRegistered = wantKeyboard;
            _mouseRegistered = wantMouse;
        }
    }

    private void UnregisterAllRawInputDevices()
    {
        var updates = new List<RawInputDevice>(capacity: 2);
        if (_keyboardRegistered)
        {
            updates.Add(new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = HidUsageGenericKeyboard,
                dwFlags = RidevRemove,
                hwndTarget = IntPtr.Zero,
            });
        }

        if (_mouseRegistered)
        {
            updates.Add(new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = HidUsageGenericMouse,
                dwFlags = RidevRemove,
                hwndTarget = IntPtr.Zero,
            });
        }

        if (updates.Count > 0)
        {
            RawInputDevice[] array = [.. updates];
            RegisterRawInputDevices(array, (uint)array.Length, (uint)RawInputDeviceSize);
        }

        _keyboardRegistered = false;
        _mouseRegistered = false;
    }

    private void HandleRawInputMessage(IntPtr hRawInput)
    {
        uint requiredSize = 0;
        if (GetRawInputData(hRawInput, RidInput, null, ref requiredSize, (uint)RawInputHeaderSize) != 0 ||
            requiredSize < RawInputHeaderSize)
        {
            return;
        }

        if (_rawInputBuffer.Length < requiredSize)
        {
            _rawInputBuffer = new byte[requiredSize];
        }

        uint bytesRead = requiredSize;
        uint result = GetRawInputData(hRawInput, RidInput, _rawInputBuffer, ref bytesRead, (uint)RawInputHeaderSize);
        if (result == uint.MaxValue || bytesRead < RawInputHeaderSize)
        {
            return;
        }

        RawInputHeader header = MemoryMarshal.Read<RawInputHeader>(_rawInputBuffer.AsSpan(0, RawInputHeaderSize));
        StateMachineTransition transition;

        if (header.dwType == RimTypeMouse)
        {
            if (bytesRead < RawInputHeaderSize + RawMouseSize)
            {
                return;
            }

            RawMouse mouse = MemoryMarshal.Read<RawMouse>(_rawInputBuffer.AsSpan(RawInputHeaderSize, RawMouseSize));
            if (mouse.usButtonFlags == 0)
            {
                return;
            }

            transition = _stateMachine.ProcessMouseInput(mouse.usButtonFlags);
        }
        else if (header.dwType == RimTypeKeyboard)
        {
            if (bytesRead < RawInputHeaderSize + RawKeyboardSize)
            {
                return;
            }

            RawKeyboard keyboard = MemoryMarshal.Read<RawKeyboard>(_rawInputBuffer.AsSpan(RawInputHeaderSize, RawKeyboardSize));
            transition = _stateMachine.ProcessKeyboardInput(keyboard.VKey, keyboard.MakeCode, keyboard.Flags);
        }
        else
        {
            return;
        }

        EnqueueEvents(transition.Events);
        if (transition.RegistrationChanged)
        {
            SyncRawInputRegistrations(Volatile.Read(ref _hwnd));
        }
    }

    private void EnqueueEvents(IReadOnlyList<ShortcutTriggeredEventArgs> events)
    {
        for (int i = 0; i < events.Count; i++)
        {
            _eventChannel.Writer.TryWrite(events[i]);
        }
    }

    private async Task DrainEventsAsync()
    {
        try
        {
            await foreach (ShortcutTriggeredEventArgs args in _eventChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    ShortcutTriggered?.Invoke(this, args);
                }
                catch
                {
                    // Isolate subscriber failures so the dispatcher loop never dies.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Point pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)]
        public ushort usFlags;

        // 2-byte alignment padding at offset 2 per WinUser.h tagRAWMOUSE union with ULONG ulButtons.
        [FieldOffset(4)]
        public ushort usButtonFlags;

        [FieldOffset(6)]
        public ushort usButtonData;

        [FieldOffset(8)]
        public uint ulRawButtons;

        [FieldOffset(12)]
        public int lLastX;

        [FieldOffset(16)]
        public int lLastY;

        [FieldOffset(20)]
        public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        [Out] byte[]? pData,
        ref uint pcbSize,
        uint cbSizeHeader);
}
