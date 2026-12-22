using Ungenuity.Audio.Windows.Input;
using Ungenuity.Core.Models.Shortcuts;

namespace Ungenuity.Tests;

public sealed class RawInputShortcutStateMachineTests
{
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkShift = 0x10;
    private const ushort VkEscape = 0x1B;
    private const ushort VkLWin = 0x5B;

    [Fact]
    public void DeviceRegistration_IsOnDemandForEnabledDeviceKindsOnly()
    {
        var sm = new RawInputShortcutStateMachine();
        Assert.False(sm.NeedsKeyboardRegistration);
        Assert.False(sm.NeedsMouseRegistration);

        var kbBinding = new ShortcutBinding(
            ShortcutAction.ToggleMicMute,
            new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F8));
        var mouseBinding = new ShortcutBinding(
            ShortcutAction.PushToMuteMic,
            new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1));

        // Disabled even with both bindings present -> registers nothing.
        sm.UpdateConfiguration(enabled: false, [kbBinding, mouseBinding]);
        Assert.False(sm.NeedsKeyboardRegistration);
        Assert.False(sm.NeedsMouseRegistration);

        // Keyboard only.
        sm.UpdateConfiguration(enabled: true, [kbBinding]);
        Assert.True(sm.NeedsKeyboardRegistration);
        Assert.False(sm.NeedsMouseRegistration);

        // Mouse only.
        sm.UpdateConfiguration(enabled: true, [mouseBinding]);
        Assert.False(sm.NeedsKeyboardRegistration);
        Assert.True(sm.NeedsMouseRegistration);

        // Capture mode needs both while enabled.
        using var cts = new CancellationTokenSource();
        var capture = sm.BeginCapture(cts.Token);
        Assert.True(capture.Transition.RegistrationChanged);
        Assert.True(sm.NeedsKeyboardRegistration);
        Assert.True(sm.NeedsMouseRegistration);

        cts.Cancel();
        Assert.False(sm.NeedsKeyboardRegistration);
        Assert.True(sm.NeedsMouseRegistration);

        // Disabling unregisters everything.
        sm.UpdateConfiguration(enabled: false, [kbBinding, mouseBinding]);
        Assert.False(sm.NeedsKeyboardRegistration);
        Assert.False(sm.NeedsMouseRegistration);
    }

    [Fact]
    public void Keyboard_SuppressesKeyRepeat_TracksLeftRightModifiers_AndFiresHoldRelease()
    {
        var sm = new RawInputShortcutStateMachine();
        sm.UpdateConfiguration(enabled: true,
        [
            new ShortcutBinding(
                ShortcutAction.ToggleEqBypass,
                new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.D, ShortcutModifiers.Ctrl | ShortcutModifiers.Alt)),
            new ShortcutBinding(
                ShortcutAction.PushToMuteMic,
                new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V)),
        ]);

        // Hold both Left Ctrl and Right Ctrl; releasing Left Ctrl should keep Ctrl active.
        sm.ProcessKeyboardInput(VkControl, 0x1D, 0);
        sm.ProcessKeyboardInput(VkControl, 0x1D, RawInputShortcutStateMachine.RiKeyE0);
        sm.ProcessKeyboardInput(VkControl, 0x1D, RawInputShortcutStateMachine.RiKeyBreak);
        sm.ProcessKeyboardInput(VkMenu, 0x38, 0);

        StateMachineTransition firstPress = sm.ProcessKeyboardInput((ushort)ShortcutKey.D, 0x20, 0);
        Assert.Single(firstPress.Events);
        Assert.Equal(ShortcutAction.ToggleEqBypass, firstPress.Events[0].Action);
        Assert.True(firstPress.Events[0].IsPressed);

        // OS key-repeat while still held must not fire Toggle again.
        StateMachineTransition repeat = sm.ProcessKeyboardInput((ushort)ShortcutKey.D, 0x20, 0);
        Assert.Empty(repeat.Events);

        sm.ProcessKeyboardInput((ushort)ShortcutKey.D, 0x20, RawInputShortcutStateMachine.RiKeyBreak);
        sm.ProcessKeyboardInput(VkMenu, 0x38, RawInputShortcutStateMachine.RiKeyBreak);
        sm.ProcessKeyboardInput(VkControl, 0x1D, RawInputShortcutStateMachine.RiKeyE0 | RawInputShortcutStateMachine.RiKeyBreak);

        // Hold action: press -> repeat ignored -> release.
        StateMachineTransition holdDown = sm.ProcessKeyboardInput((ushort)ShortcutKey.V, 0x2F, 0);
        Assert.Single(holdDown.Events);
        Assert.Equal(ShortcutAction.PushToMuteMic, holdDown.Events[0].Action);
        Assert.True(holdDown.Events[0].IsPressed);

        Assert.Empty(sm.ProcessKeyboardInput((ushort)ShortcutKey.V, 0x2F, 0).Events);

        StateMachineTransition holdUp = sm.ProcessKeyboardInput((ushort)ShortcutKey.V, 0x2F, RawInputShortcutStateMachine.RiKeyBreak);
        Assert.Single(holdUp.Events);
        Assert.Equal(ShortcutAction.PushToMuteMic, holdUp.Events[0].Action);
        Assert.False(holdUp.Events[0].IsPressed);
    }

    [Fact]
    public void FailsafeHoldRelease_FiresOnDisable_BindingChange_AndDispose()
    {
        var holdBinding = new ShortcutBinding(
            ShortcutAction.PushToMuteMic,
            new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX2));

        // 1. Master disable while held.
        var sm = new RawInputShortcutStateMachine();
        sm.UpdateConfiguration(enabled: true, [holdBinding]);
        Assert.Single(sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseButton5Down).Events);

        StateMachineTransition disableTransition = sm.UpdateConfiguration(enabled: false, [holdBinding]);
        Assert.Single(disableTransition.Events);
        Assert.Equal(ShortcutAction.PushToMuteMic, disableTransition.Events[0].Action);
        Assert.False(disableTransition.Events[0].IsPressed);

        // 2. Binding removed while held.
        sm.UpdateConfiguration(enabled: true, [holdBinding]);
        Assert.Single(sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseButton5Down).Events);

        StateMachineTransition rebindTransition = sm.UpdateConfiguration(enabled: true, []);
        Assert.Single(rebindTransition.Events);
        Assert.False(rebindTransition.Events[0].IsPressed);

        // 3. Release button, re-add binding, press again, then dispose while held.
        Assert.Empty(sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseButton5Up).Events);
        sm.UpdateConfiguration(enabled: true, [holdBinding]);
        Assert.Single(sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseButton5Down).Events);

        IReadOnlyList<ShortcutTriggeredEventArgs> disposeEvents = sm.DisposeAndReleaseHolds();
        Assert.Single(disposeEvents);
        Assert.False(disposeEvents[0].IsPressed);
    }

    [Fact]
    public void MouseInput_IgnoresUnsupportedFlags_AndSupportsMiddleX1X2WithModifiers()
    {
        var sm = new RawInputShortcutStateMachine();
        sm.UpdateConfiguration(enabled: true,
        [
            new ShortcutBinding(
                ShortcutAction.ToggleMicMute,
                new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1, ShortcutModifiers.Ctrl)),
            new ShortcutBinding(
                ShortcutAction.ToggleRnNoise,
                new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseMiddle)),
        ]);

        // Movement (0), Left (0x0001/0x0002), Right (0x0004/0x0008), Wheel (0x0400/0x0800) are all ignored.
        Assert.Empty(sm.ProcessMouseInput(0x0000).Events);
        Assert.Empty(sm.ProcessMouseInput(0x0001 | 0x0002 | 0x0004 | 0x0008 | 0x0400 | 0x0800).Events);

        // Middle click without modifiers fires ToggleRnNoise.
        StateMachineTransition middle = sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseMiddleButtonDown);
        Assert.Single(middle.Events);
        Assert.Equal(ShortcutAction.ToggleRnNoise, middle.Events[0].Action);
        sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseMiddleButtonUp);

        // Ctrl + X1 fires ToggleMicMute.
        sm.ProcessKeyboardInput(VkControl, 0x1D, 0);
        StateMachineTransition ctrlX1 = sm.ProcessMouseInput(RawInputShortcutStateMachine.RiMouseButton4Down);
        Assert.Single(ctrlX1.Events);
        Assert.Equal(ShortcutAction.ToggleMicMute, ctrlX1.Events[0].Action);
    }

    [Fact]
    public async Task CaptureMode_ReturnsNullWhenDisabled_CancelsOnEscape_CapsModifiersAtTwo_AndSuppressesDispatch()
    {
        var sm = new RawInputShortcutStateMachine();
        ShortcutTrigger? disabledCapture = await sm.BeginCapture(CancellationToken.None).Task;
        Assert.Null(disabledCapture);

        sm.UpdateConfiguration(enabled: true,
        [
            new ShortcutBinding(
                ShortcutAction.ToggleMicMute,
                new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M)),
        ]);

        // Escape cancels capture.
        (Task<ShortcutTrigger?> escTask, _) = sm.BeginCapture(CancellationToken.None);
        Assert.Empty(sm.ProcessKeyboardInput((ushort)ShortcutKey.M, 0x32, RawInputShortcutStateMachine.RiKeyBreak).Events);
        sm.ProcessKeyboardInput(VkEscape, 0x01, 0);
        Assert.Null(await escTask);

        // Holding 3 modifiers caps captured modifiers to 2 (canonical Ctrl + Alt).
        (Task<ShortcutTrigger?> capTask, _) = sm.BeginCapture(CancellationToken.None);
        sm.ProcessKeyboardInput(VkControl, 0x1D, 0);
        sm.ProcessKeyboardInput(VkMenu, 0x38, 0);
        sm.ProcessKeyboardInput(VkShift, 0x2A, 0);
        sm.ProcessKeyboardInput(VkLWin, 0x5B, 0);
        StateMachineTransition capturedTransition = sm.ProcessKeyboardInput((ushort)ShortcutKey.M, 0x32, 0);
        Assert.Empty(capturedTransition.Events); // Normal dispatch suppressed while capturing.

        ShortcutTrigger? captured = await capTask;
        Assert.NotNull(captured);
        Assert.Equal(ShortcutInputKind.Keyboard, captured.InputKind);
        Assert.Equal(ShortcutKey.M, captured.Key);
        Assert.Equal(ShortcutModifiers.Ctrl | ShortcutModifiers.Alt, captured.Modifiers);
        Assert.True(captured.IsValid);

        // Master disable cancels an active capture with null.
        (Task<ShortcutTrigger?> disableCapTask, _) = sm.BeginCapture(CancellationToken.None);
        sm.UpdateConfiguration(enabled: false, []);
        Assert.Null(await disableCapTask);
    }
}
