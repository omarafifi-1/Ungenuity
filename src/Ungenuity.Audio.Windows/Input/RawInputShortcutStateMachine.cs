using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Audio.Windows.Input;

internal readonly record struct StateMachineTransition(
    IReadOnlyList<ShortcutTriggeredEventArgs> Events,
    bool RegistrationChanged);

/// <summary>
/// Thread-safe state machine backing Win32 Raw Input global shortcut handling.
/// Tracks configuration, on-demand device registration flags, left/right modifiers,
/// key-repeat suppression, active hold actions, and interactive trigger capture.
/// </summary>
internal sealed class RawInputShortcutStateMachine
{
    internal const ushort RiKeyBreak = 0x0001;
    internal const ushort RiKeyE0 = 0x0002;
    internal const ushort RiMouseMiddleButtonDown = 0x0010;
    internal const ushort RiMouseMiddleButtonUp = 0x0020;
    internal const ushort RiMouseButton4Down = 0x0040;
    internal const ushort RiMouseButton4Up = 0x0080;
    internal const ushort RiMouseButton5Down = 0x0100;
    internal const ushort RiMouseButton5Up = 0x0200;
    private const ushort SupportedMouseButtonMask =
        RiMouseMiddleButtonDown |
        RiMouseMiddleButtonUp |
        RiMouseButton4Down |
        RiMouseButton4Up |
        RiMouseButton5Down |
        RiMouseButton5Up;

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkEscape = 0x1B;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkLShift = 0xA0;
    private const ushort VkRShift = 0xA1;
    private const ushort VkLControl = 0xA2;
    private const ushort VkRControl = 0xA3;
    private const ushort VkLMenu = 0xA4;
    private const ushort VkRMenu = 0xA5;
    private const ushort VkOverrun = 0xFF;
    private const ushort RightShiftMakeCode = 0x36;

    private readonly Lock _gate = new();
    private readonly List<ShortcutBinding> _activeBindings = [];
    private readonly HashSet<ShortcutKey> _pressedKeys = [];
    private readonly Dictionary<ShortcutAction, (ShortcutKey Key, ShortcutTrigger Trigger)> _activeHolds = [];

    private bool _enabled;
    private bool _hasEnabledKeyboardBinding;
    private bool _hasEnabledMouseBinding;

    private bool _leftCtrlDown;
    private bool _rightCtrlDown;
    private bool _leftAltDown;
    private bool _rightAltDown;
    private bool _leftShiftDown;
    private bool _rightShiftDown;
    private bool _leftWinDown;
    private bool _rightWinDown;

    private TaskCompletionSource<ShortcutTrigger?>? _captureTcs;
    private CancellationTokenRegistration _captureCtRegistration;

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
    }

    public bool NeedsKeyboardRegistration
    {
        get
        {
            lock (_gate)
            {
                return _enabled && (_hasEnabledKeyboardBinding || _captureTcs is not null);
            }
        }
    }

    public bool NeedsMouseRegistration
    {
        get
        {
            lock (_gate)
            {
                return _enabled && (_hasEnabledMouseBinding || _captureTcs is not null);
            }
        }
    }

    public (bool Keyboard, bool Mouse) GetDesiredRegistration()
    {
        lock (_gate)
        {
            if (!_enabled)
            {
                return (false, false);
            }

            bool capturing = _captureTcs is not null;
            return (_hasEnabledKeyboardBinding || capturing, _hasEnabledMouseBinding || capturing);
        }
    }

    public StateMachineTransition UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        List<ShortcutTriggeredEventArgs>? events = null;
        TaskCompletionSource<ShortcutTrigger?>? captureToCancel = null;
        CancellationTokenRegistration ctToDispose = default;
        bool registrationChanged;

        lock (_gate)
        {
            bool prevKb = _enabled && (_hasEnabledKeyboardBinding || _captureTcs is not null);
            bool prevMouse = _enabled && (_hasEnabledMouseBinding || _captureTcs is not null);

            _enabled = enabled;
            _activeBindings.Clear();
            _hasEnabledKeyboardBinding = false;
            _hasEnabledMouseBinding = false;

            foreach (ShortcutBinding binding in bindings)
            {
                if (!binding.IsEnabled || binding.Trigger is null || !binding.Trigger.IsValid)
                {
                    continue;
                }

                _activeBindings.Add(binding);
                if (binding.Trigger.InputKind == ShortcutInputKind.Keyboard)
                {
                    _hasEnabledKeyboardBinding = true;
                }
                else
                {
                    _hasEnabledMouseBinding = true;
                }
            }

            if (!_enabled)
            {
                if (_captureTcs is not null)
                {
                    captureToCancel = _captureTcs;
                    ctToDispose = _captureCtRegistration;
                    _captureTcs = null;
                    _captureCtRegistration = default;
                }

                events = ReleaseAllHoldsLocked();
                ClearPressedStateLocked();
            }
            else if (_activeHolds.Count > 0)
            {
                // Release any active hold whose action was removed, disabled, or rebound to a different trigger.
                List<ShortcutAction>? toRelease = null;
                foreach ((ShortcutAction action, (_, ShortcutTrigger boundTrigger)) in _activeHolds)
                {
                    bool stillBound = _activeBindings.Any(b => b.Action == action && b.Trigger == boundTrigger);
                    if (!stillBound)
                    {
                        toRelease ??= [];
                        toRelease.Add(action);
                    }
                }

                if (toRelease is not null)
                {
                    events = [];
                    foreach (ShortcutAction action in toRelease)
                    {
                        _activeHolds.Remove(action);
                        events.Add(new ShortcutTriggeredEventArgs(action, isPressed: false));
                    }
                }
            }

            bool nextKb = _enabled && (_hasEnabledKeyboardBinding || _captureTcs is not null);
            bool nextMouse = _enabled && (_hasEnabledMouseBinding || _captureTcs is not null);
            registrationChanged = prevKb != nextKb || prevMouse != nextMouse;
        }

        ctToDispose.Dispose();
        captureToCancel?.TrySetResult(null);

        return new StateMachineTransition(
            events is not null ? events : [],
            registrationChanged);
    }

    public (Task<ShortcutTrigger?> Task, StateMachineTransition Transition) BeginCapture(
        CancellationToken cancellationToken,
        Action? onCanceledRegistrationChanged = null)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return (Task.FromResult<ShortcutTrigger?>(null), new StateMachineTransition([], false));
        }

        TaskCompletionSource<ShortcutTrigger?>? priorCapture = null;
        CancellationTokenRegistration priorRegistration = default;
        TaskCompletionSource<ShortcutTrigger?> nextCapture;
        List<ShortcutTriggeredEventArgs>? events;
        bool registrationChanged;

        lock (_gate)
        {
            if (!_enabled)
            {
                return (Task.FromResult<ShortcutTrigger?>(null), new StateMachineTransition([], false));
            }

            bool prevKb = _hasEnabledKeyboardBinding || _captureTcs is not null;
            bool prevMouse = _hasEnabledMouseBinding || _captureTcs is not null;

            if (_captureTcs is not null)
            {
                priorCapture = _captureTcs;
                priorRegistration = _captureCtRegistration;
                _captureTcs = null;
                _captureCtRegistration = default;
            }

            events = ReleaseAllHoldsLocked();
            nextCapture = new TaskCompletionSource<ShortcutTrigger?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _captureTcs = nextCapture;

            if (cancellationToken.CanBeCanceled)
            {
                _captureCtRegistration = cancellationToken.Register(() =>
                {
                    if (CancelCaptureIfCurrent(nextCapture))
                    {
                        onCanceledRegistrationChanged?.Invoke();
                    }
                });
            }

            // Capture always needs both keyboard and mouse registered while enabled.
            registrationChanged = !prevKb || !prevMouse;
        }

        priorRegistration.Dispose();
        priorCapture?.TrySetResult(null);

        return (
            nextCapture.Task,
            new StateMachineTransition(events is not null ? events : [], registrationChanged));
    }

    public StateMachineTransition ProcessKeyboardInput(ushort vKey, ushort makeCode, ushort flags)
    {
        if (vKey == VkOverrun)
        {
            return new StateMachineTransition([], false);
        }

        bool isKeyUp = (flags & RiKeyBreak) != 0;
        bool isE0 = (flags & RiKeyE0) != 0;

        TaskCompletionSource<ShortcutTrigger?>? captureToComplete = null;
        ShortcutTrigger? capturedResult = null;
        CancellationTokenRegistration ctToDispose = default;
        List<ShortcutTriggeredEventArgs>? events = null;
        bool registrationChanged = false;

        lock (_gate)
        {
            if (!_enabled)
            {
                return new StateMachineTransition([], false);
            }

            if (TryUpdateModifierStateLocked(vKey, makeCode, isE0, !isKeyUp))
            {
                return new StateMachineTransition([], false);
            }

            if (_captureTcs is not null)
            {
                if (isKeyUp)
                {
                    ShortcutKey? releasedKey = MapVirtualKeyToShortcutKey(vKey);
                    if (releasedKey.HasValue)
                    {
                        _pressedKeys.Remove(releasedKey.Value);
                    }

                    return new StateMachineTransition([], false);
                }

                if (vKey == VkEscape)
                {
                    (captureToComplete, ctToDispose, registrationChanged) = CompleteCaptureLocked();
                    capturedResult = null;
                }
                else
                {
                    ShortcutKey? mapped = MapVirtualKeyToShortcutKey(vKey);
                    if (mapped.HasValue)
                    {
                        _pressedKeys.Add(mapped.Value);
                        ShortcutModifiers modifiers = CapModifiersToMax(GetCurrentModifiersLocked(), ShortcutTrigger.MaxModifiers);
                        capturedResult = new ShortcutTrigger(ShortcutInputKind.Keyboard, mapped.Value, modifiers);
                        (captureToComplete, ctToDispose, registrationChanged) = CompleteCaptureLocked();
                    }
                }
            }
            else
            {
                ShortcutKey? mapped = MapVirtualKeyToShortcutKey(vKey);
                if (!mapped.HasValue)
                {
                    return new StateMachineTransition([], false);
                }

                events = HandleKeyTransitionLocked(ShortcutInputKind.Keyboard, mapped.Value, !isKeyUp);
            }
        }

        ctToDispose.Dispose();
        captureToComplete?.TrySetResult(capturedResult);

        return new StateMachineTransition(
            events is not null ? events : [],
            registrationChanged);
    }

    public StateMachineTransition ProcessMouseInput(ushort buttonFlags)
    {
        ushort relevantFlags = (ushort)(buttonFlags & SupportedMouseButtonMask);
        if (relevantFlags == 0)
        {
            return new StateMachineTransition([], false);
        }

        TaskCompletionSource<ShortcutTrigger?>? captureToComplete = null;
        ShortcutTrigger? capturedResult = null;
        CancellationTokenRegistration ctToDispose = default;
        List<ShortcutTriggeredEventArgs>? events = null;
        bool registrationChanged = false;

        lock (_gate)
        {
            if (!_enabled)
            {
                return new StateMachineTransition([], false);
            }

            Span<(ShortcutKey Key, bool IsDown)> transitions = stackalloc (ShortcutKey, bool)[6];
            int count = 0;

            if ((relevantFlags & RiMouseMiddleButtonDown) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseMiddle, true);
            }

            if ((relevantFlags & RiMouseMiddleButtonUp) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseMiddle, false);
            }

            if ((relevantFlags & RiMouseButton4Down) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseX1, true);
            }

            if ((relevantFlags & RiMouseButton4Up) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseX1, false);
            }

            if ((relevantFlags & RiMouseButton5Down) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseX2, true);
            }

            if ((relevantFlags & RiMouseButton5Up) != 0)
            {
                transitions[count++] = (ShortcutKey.MouseX2, false);
            }

            for (int i = 0; i < count; i++)
            {
                (ShortcutKey key, bool isDown) = transitions[i];

                if (_captureTcs is not null)
                {
                    if (!isDown)
                    {
                        _pressedKeys.Remove(key);
                        continue;
                    }

                    _pressedKeys.Add(key);
                    ShortcutModifiers modifiers = CapModifiersToMax(GetCurrentModifiersLocked(), ShortcutTrigger.MaxModifiers);
                    capturedResult = new ShortcutTrigger(ShortcutInputKind.MouseButton, key, modifiers);
                    (captureToComplete, ctToDispose, registrationChanged) = CompleteCaptureLocked();
                    break;
                }

                List<ShortcutTriggeredEventArgs>? stepEvents =
                    HandleKeyTransitionLocked(ShortcutInputKind.MouseButton, key, isDown);
                if (stepEvents is not null)
                {
                    events ??= [];
                    events.AddRange(stepEvents);
                }
            }
        }

        ctToDispose.Dispose();
        captureToComplete?.TrySetResult(capturedResult);

        return new StateMachineTransition(
            events is not null ? events : [],
            registrationChanged);
    }

    public IReadOnlyList<ShortcutTriggeredEventArgs> DisposeAndReleaseHolds()
    {
        TaskCompletionSource<ShortcutTrigger?>? captureToCancel = null;
        CancellationTokenRegistration ctToDispose = default;
        List<ShortcutTriggeredEventArgs>? events;

        lock (_gate)
        {
            _enabled = false;
            _activeBindings.Clear();
            _hasEnabledKeyboardBinding = false;
            _hasEnabledMouseBinding = false;

            if (_captureTcs is not null)
            {
                captureToCancel = _captureTcs;
                ctToDispose = _captureCtRegistration;
                _captureTcs = null;
                _captureCtRegistration = default;
            }

            events = ReleaseAllHoldsLocked();
            ClearPressedStateLocked();
        }

        ctToDispose.Dispose();
        captureToCancel?.TrySetResult(null);

        return events is not null ? events : [];
    }

    private bool CancelCaptureIfCurrent(TaskCompletionSource<ShortcutTrigger?> target)
    {
        CancellationTokenRegistration ctToDispose = default;
        bool registrationChanged = false;

        lock (_gate)
        {
            if (!ReferenceEquals(_captureTcs, target))
            {
                return false;
            }

            (_, ctToDispose, registrationChanged) = CompleteCaptureLocked();
        }

        ctToDispose.Dispose();
        target.TrySetResult(null);
        return registrationChanged;
    }

    private (TaskCompletionSource<ShortcutTrigger?>? Tcs, CancellationTokenRegistration CtReg, bool RegistrationChanged)
        CompleteCaptureLocked()
    {
        TaskCompletionSource<ShortcutTrigger?>? tcs = _captureTcs;
        CancellationTokenRegistration ctReg = _captureCtRegistration;
        _captureTcs = null;
        _captureCtRegistration = default;

        bool regChanged = _enabled && (!_hasEnabledKeyboardBinding || !_hasEnabledMouseBinding);
        return (tcs, ctReg, regChanged);
    }

    private List<ShortcutTriggeredEventArgs>? HandleKeyTransitionLocked(
        ShortcutInputKind inputKind,
        ShortcutKey key,
        bool isDown)
    {
        if (isDown)
        {
            // Suppress OS key-repeat for both Toggle and Hold activations.
            if (!_pressedKeys.Add(key))
            {
                return null;
            }

            ShortcutModifiers currentModifiers = GetCurrentModifiersLocked();
            List<ShortcutTriggeredEventArgs>? events = null;

            foreach (ShortcutBinding binding in _activeBindings)
            {
                ShortcutTrigger? trigger = binding.Trigger;
                if (trigger is null ||
                    trigger.InputKind != inputKind ||
                    trigger.Key != key ||
                    trigger.Modifiers != currentModifiers)
                {
                    continue;
                }

                if (binding.Action.GetActivationMode() == ShortcutActivationMode.Hold)
                {
                    if (!_activeHolds.ContainsKey(binding.Action))
                    {
                        _activeHolds[binding.Action] = (key, trigger);
                        events ??= [];
                        events.Add(new ShortcutTriggeredEventArgs(binding.Action, isPressed: true));
                    }
                }
                else
                {
                    events ??= [];
                    events.Add(new ShortcutTriggeredEventArgs(binding.Action, isPressed: true));
                }
            }

            return events;
        }

        _pressedKeys.Remove(key);
        if (_activeHolds.Count == 0)
        {
            return null;
        }

        List<ShortcutAction>? holdsToRelease = null;
        foreach ((ShortcutAction action, (ShortcutKey holdKey, _)) in _activeHolds)
        {
            if (holdKey == key)
            {
                holdsToRelease ??= [];
                holdsToRelease.Add(action);
            }
        }

        if (holdsToRelease is null)
        {
            return null;
        }

        var releaseEvents = new List<ShortcutTriggeredEventArgs>(holdsToRelease.Count);
        foreach (ShortcutAction action in holdsToRelease)
        {
            _activeHolds.Remove(action);
            releaseEvents.Add(new ShortcutTriggeredEventArgs(action, isPressed: false));
        }

        return releaseEvents;
    }

    private List<ShortcutTriggeredEventArgs>? ReleaseAllHoldsLocked()
    {
        if (_activeHolds.Count == 0)
        {
            return null;
        }

        var events = new List<ShortcutTriggeredEventArgs>(_activeHolds.Count);
        foreach (ShortcutAction action in _activeHolds.Keys)
        {
            events.Add(new ShortcutTriggeredEventArgs(action, isPressed: false));
        }

        _activeHolds.Clear();
        return events;
    }

    private void ClearPressedStateLocked()
    {
        _pressedKeys.Clear();
        _leftCtrlDown = false;
        _rightCtrlDown = false;
        _leftAltDown = false;
        _rightAltDown = false;
        _leftShiftDown = false;
        _rightShiftDown = false;
        _leftWinDown = false;
        _rightWinDown = false;
    }

    private bool TryUpdateModifierStateLocked(ushort vKey, ushort makeCode, bool isE0, bool isDown)
    {
        switch (vKey)
        {
            case VkControl:
                if (isE0)
                {
                    _rightCtrlDown = isDown;
                }
                else
                {
                    _leftCtrlDown = isDown;
                }
                return true;
            case VkLControl:
                _leftCtrlDown = isDown;
                return true;
            case VkRControl:
                _rightCtrlDown = isDown;
                return true;
            case VkMenu:
                if (isE0)
                {
                    _rightAltDown = isDown;
                }
                else
                {
                    _leftAltDown = isDown;
                }
                return true;
            case VkLMenu:
                _leftAltDown = isDown;
                return true;
            case VkRMenu:
                _rightAltDown = isDown;
                return true;
            case VkShift:
                if (makeCode == RightShiftMakeCode)
                {
                    _rightShiftDown = isDown;
                }
                else
                {
                    _leftShiftDown = isDown;
                }
                return true;
            case VkLShift:
                _leftShiftDown = isDown;
                return true;
            case VkRShift:
                _rightShiftDown = isDown;
                return true;
            case VkLWin:
                _leftWinDown = isDown;
                return true;
            case VkRWin:
                _rightWinDown = isDown;
                return true;
            default:
                return false;
        }
    }

    private ShortcutModifiers GetCurrentModifiersLocked()
    {
        ShortcutModifiers mods = ShortcutModifiers.None;
        if (_leftCtrlDown || _rightCtrlDown)
        {
            mods |= ShortcutModifiers.Ctrl;
        }

        if (_leftAltDown || _rightAltDown)
        {
            mods |= ShortcutModifiers.Alt;
        }

        if (_leftShiftDown || _rightShiftDown)
        {
            mods |= ShortcutModifiers.Shift;
        }

        if (_leftWinDown || _rightWinDown)
        {
            mods |= ShortcutModifiers.Win;
        }

        return mods;
    }

    internal static ShortcutModifiers CapModifiersToMax(ShortcutModifiers modifiers, int maxCount)
    {
        ShortcutModifiers result = ShortcutModifiers.None;
        int count = 0;

        if (modifiers.HasFlag(ShortcutModifiers.Ctrl) && count < maxCount)
        {
            result |= ShortcutModifiers.Ctrl;
            count++;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Alt) && count < maxCount)
        {
            result |= ShortcutModifiers.Alt;
            count++;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Shift) && count < maxCount)
        {
            result |= ShortcutModifiers.Shift;
            count++;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Win) && count < maxCount)
        {
            result |= ShortcutModifiers.Win;
        }

        return result;
    }

    internal static ShortcutKey? MapVirtualKeyToShortcutKey(ushort vKey)
    {
        var candidate = (ShortcutKey)vKey;
        if (ShortcutTrigger.IsMouseKey(candidate))
        {
            return null;
        }

        return Enum.IsDefined(candidate) ? candidate : null;
    }
}
