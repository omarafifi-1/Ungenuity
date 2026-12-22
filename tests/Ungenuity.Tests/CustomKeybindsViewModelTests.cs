using System.Buffers.Binary;
using Ungenuity.Audio.Windows.Input;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Core.Models.Shortcuts;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class CustomKeybindsViewModelTests
{
    [Fact]
    public async Task Items_AreInFixedOrder_WithExpectedTitlesAndModeBadges()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        await harness.MainViewModel.InitializeAsync();

        var items = harness.CustomKeybinds.Items;
        Assert.Equal(6, items.Count);

        Assert.Equal(ShortcutAction.ToggleMicMute, items[0].Action);
        Assert.Equal("Mic Mute", items[0].Title);
        Assert.Equal("TOGGLE", items[0].ModeBadge);

        Assert.Equal(ShortcutAction.PushToMuteMic, items[1].Action);
        Assert.Equal("Push-to-Mute Mic", items[1].Title);
        Assert.Equal("HOLD", items[1].ModeBadge);

        Assert.Equal(ShortcutAction.ToggleSidetone, items[2].Action);
        Assert.Equal("Sidetone", items[2].Title);
        Assert.Equal("TOGGLE", items[2].ModeBadge);

        Assert.Equal(ShortcutAction.ToggleEqBypass, items[3].Action);
        Assert.Equal("Playback EQ Bypass", items[3].Title);
        Assert.Equal("TOGGLE", items[3].ModeBadge);

        Assert.Equal(ShortcutAction.ToggleRnNoise, items[4].Action);
        Assert.Equal("Mic RNNoise", items[4].Title);
        Assert.Equal("TOGGLE", items[4].ModeBadge);

        Assert.Equal(ShortcutAction.ToggleSpatialAudio, items[5].Action);
        Assert.Equal("Spatial Audio", items[5].Title);
        Assert.Equal("TOGGLE", items[5].ModeBadge);
    }

    [Fact]
    public async Task MasterToggle_OffPreservesBindingsCancelsCaptureAndDisablesEditing_OnRestoresEditing()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        var micTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M, ShortcutModifiers.Ctrl);
        var eqTrigger = new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1);

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            AudioCuesEnabled = true,
            Bindings =
            [
                new(ShortcutAction.ToggleMicMute, micTrigger),
                new(ShortcutAction.ToggleEqBypass, eqTrigger),
            ],
        });
        await harness.MainViewModel.InitializeAsync();

        Assert.True(harness.CustomKeybinds.AreBindingsEditable);
        Assert.Equal(micTrigger, harness.CustomKeybinds.Items[0].Trigger);
        Assert.Equal(eqTrigger, harness.CustomKeybinds.Items[3].Trigger);

        var captureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.FakeService.CaptureHandler = async ct =>
        {
            captureStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };

        Task captureTask = harness.CustomKeybinds.Items[0].StartOrCancelCaptureCommand.ExecuteAsync(null);
        await captureStarted.Task;
        Assert.True(harness.CustomKeybinds.Items[0].IsCapturing);

        // Turn master toggle OFF via CustomKeybindsViewModel.
        harness.CustomKeybinds.IsShortcutsEnabled = false;
        await captureTask;

        Assert.False(harness.CustomKeybinds.IsShortcutsEnabled);
        Assert.False(harness.CustomKeybinds.AreBindingsEditable);
        Assert.False(harness.CustomKeybinds.Items[0].IsCapturing);
        Assert.False(harness.FakeService.IsEnabled);
        Assert.False(harness.SettingsStore.Load().Shortcuts.Enabled);
        Assert.Equal(2, harness.SettingsStore.Load().Shortcuts.Bindings.Count);
        Assert.Equal(micTrigger, harness.CustomKeybinds.Items[0].Trigger);
        Assert.Equal(eqTrigger, harness.CustomKeybinds.Items[3].Trigger);

        // Turn master toggle ON again -> editing restored & bindings pushed back to service.
        harness.CustomKeybinds.IsShortcutsEnabled = true;
        Assert.True(harness.CustomKeybinds.AreBindingsEditable);
        Assert.True(harness.FakeService.IsEnabled);
        Assert.Equal(2, harness.FakeService.ConfiguredBindings.Count);
    }

    [Fact]
    public async Task CaptureFlow_ValidTriggerSaves_NullLeavesExistingUntouched_CancelWorks()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        var initialTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F8);
        var nextTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.D, ShortcutModifiers.Ctrl | ShortcutModifiers.Alt);

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings = [new(ShortcutAction.ToggleEqBypass, initialTrigger)],
        });
        await harness.MainViewModel.InitializeAsync();

        CustomKeybindItemViewModel eqRow = harness.CustomKeybinds.Items[3];
        Assert.Equal(initialTrigger, eqRow.Trigger);

        // Returning null (Escape) keeps previous binding intact.
        harness.FakeService.CaptureHandler = _ => Task.FromResult<ShortcutTrigger?>(null);
        await eqRow.StartOrCancelCaptureCommand.ExecuteAsync(null);
        Assert.False(eqRow.IsCapturing);
        Assert.Equal(initialTrigger, eqRow.Trigger);

        // Clicking Cancel on an active capture cancels and leaves previous binding intact.
        var inFlightStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.FakeService.CaptureHandler = async ct =>
        {
            inFlightStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return nextTrigger;
        };

        Task activeTask = eqRow.StartOrCancelCaptureCommand.ExecuteAsync(null);
        await inFlightStarted.Task;
        Assert.True(eqRow.IsCapturing);
        Assert.Equal("Cancel", eqRow.RecordButtonLabel);
        Assert.Equal(CustomKeybindItemViewModel.CapturePromptText, eqRow.TriggerDisplay);
        Assert.True(eqRow.StartOrCancelCaptureCommand.CanExecute(null));

        await eqRow.StartOrCancelCaptureCommand.ExecuteAsync(null);
        await activeTask;
        Assert.False(eqRow.IsCapturing);
        Assert.Equal(initialTrigger, eqRow.Trigger);

        // Valid captured trigger updates row and persists to settings store.
        harness.FakeService.CaptureHandler = _ => Task.FromResult<ShortcutTrigger?>(nextTrigger);
        await eqRow.StartOrCancelCaptureCommand.ExecuteAsync(null);
        Assert.False(eqRow.IsCapturing);
        Assert.Equal(nextTrigger, eqRow.Trigger);
        Assert.Equal(nextTrigger, harness.SettingsStore.Load().Shortcuts.Bindings.Single(b => b.Action == ShortcutAction.ToggleEqBypass).Trigger);
    }

    [Fact]
    public async Task StartingCaptureOnRowB_CancelsActiveCaptureOnRowA()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings { Enabled = true });
        await harness.MainViewModel.InitializeAsync();

        CustomKeybindItemViewModel rowA = harness.CustomKeybinds.Items[0];
        CustomKeybindItemViewModel rowB = harness.CustomKeybinds.Items[1];
        var rowATrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F6);
        var rowBTrigger = new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX2);

        var rowAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rowACanceled = false;
        int callCount = 0;
        harness.FakeService.CaptureHandler = async ct =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
            {
                rowAStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return rowATrigger;
                }
                catch (OperationCanceledException)
                {
                    rowACanceled = true;
                    return null;
                }
            }

            return rowBTrigger;
        };

        Task taskA = rowA.StartOrCancelCaptureCommand.ExecuteAsync(null);
        await rowAStarted.Task;
        Assert.True(rowA.IsCapturing);

        await rowB.StartOrCancelCaptureCommand.ExecuteAsync(null);
        await taskA;

        Assert.True(rowACanceled);
        Assert.False(rowA.IsCapturing);
        Assert.Null(rowA.Trigger);
        Assert.False(rowB.IsCapturing);
        Assert.Equal(rowBTrigger, rowB.Trigger);
    }

    [Fact]
    public async Task ClearBinding_RemovesOnlyTargetedRow()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        var micTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M, ShortcutModifiers.Ctrl);
        var rnNoiseTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.N, ShortcutModifiers.Ctrl);

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings =
            [
                new(ShortcutAction.ToggleMicMute, micTrigger),
                new(ShortcutAction.ToggleRnNoise, rnNoiseTrigger),
            ],
        });
        await harness.MainViewModel.InitializeAsync();

        harness.CustomKeybinds.Items[0].ClearBindingCommand.Execute(null);

        Assert.Null(harness.CustomKeybinds.Items[0].Trigger);
        Assert.Equal(rnNoiseTrigger, harness.CustomKeybinds.Items[4].Trigger);
        IReadOnlyList<ShortcutBinding> persisted = harness.SettingsStore.Load().Shortcuts.Bindings;
        Assert.Single(persisted);
        Assert.Equal(ShortcutAction.ToggleRnNoise, persisted[0].Action);
    }

    [Fact]
    public async Task DuplicateTriggerDetection_MarksBothConflictingRows_AndClearsWhenResolved()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        var shared = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F9);

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings =
            [
                new(ShortcutAction.ToggleMicMute, shared),
                new(ShortcutAction.ToggleSpatialAudio, shared),
            ],
        });
        await harness.MainViewModel.InitializeAsync();

        CustomKeybindItemViewModel micRow = harness.CustomKeybinds.Items[0];
        CustomKeybindItemViewModel spatialRow = harness.CustomKeybinds.Items[5];

        Assert.True(micRow.HasConflict);
        Assert.Contains("Spatial Audio", micRow.ConflictMessage);
        Assert.True(spatialRow.HasConflict);
        Assert.Contains("Mic Mute", spatialRow.ConflictMessage);

        spatialRow.ClearBindingCommand.Execute(null);

        Assert.False(micRow.HasConflict);
        Assert.Equal(string.Empty, micRow.ConflictMessage);
        Assert.False(spatialRow.HasConflict);
        Assert.Equal(string.Empty, spatialRow.ConflictMessage);
    }

    [Fact]
    public async Task BareTypingKeyHint_MatchesOnlyUnmodifiedTypingKeys()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings =
            [
                new(ShortcutAction.ToggleMicMute, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V)),
                new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V, ShortcutModifiers.Ctrl)),
                new(ShortcutAction.ToggleEqBypass, new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1)),
            ],
        });
        await harness.MainViewModel.InitializeAsync();

        Assert.True(harness.CustomKeybinds.Items[0].ShowBareTypingKeyHint);
        Assert.False(harness.CustomKeybinds.Items[1].ShowBareTypingKeyHint);
        Assert.False(harness.CustomKeybinds.Items[3].ShowBareTypingKeyHint);
    }

    [Fact]
    public async Task SwitchingTabsAndHidingWindow_CancelActiveCapture()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings { Enabled = true });
        await harness.MainViewModel.InitializeAsync();

        harness.MainViewModel.OnWindowVisibilityChanged(true);
        harness.MainViewModel.SelectedTabIndex = 5;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.FakeService.CaptureHandler = async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };

        Task firstCapture = harness.CustomKeybinds.Items[0].StartOrCancelCaptureCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(harness.CustomKeybinds.Items[0].IsCapturing);

        // Switching away from Custom Keybinds tab cancels active capture.
        harness.MainViewModel.SelectedTabIndex = 0;
        await firstCapture;
        Assert.False(harness.CustomKeybinds.Items[0].IsCapturing);

        // Minimizing / hiding window cancels active capture.
        started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.MainViewModel.SelectedTabIndex = 5;
        Task secondCapture = harness.CustomKeybinds.Items[1].StartOrCancelCaptureCommand.ExecuteAsync(null);
        await started.Task;
        Assert.True(harness.CustomKeybinds.Items[1].IsCapturing);

        harness.MainViewModel.OnWindowVisibilityChanged(false);
        await secondCapture;
        Assert.False(harness.CustomKeybinds.Items[1].IsCapturing);
    }

    [Fact]
    public async Task SidetoneCapabilityNote_ShownWhenUnsupported_WithoutDeletingSavedBinding()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.BatteryStatus);
        var sidetoneTrigger = new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F7);

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings = [new(ShortcutAction.ToggleSidetone, sidetoneTrigger)],
        });
        await harness.MainViewModel.InitializeAsync();

        CustomKeybindItemViewModel sidetoneRow = harness.CustomKeybinds.Items[2];
        Assert.True(sidetoneRow.HasCapabilityNote);
        Assert.Equal(sidetoneTrigger, sidetoneRow.Trigger);
        Assert.Equal(sidetoneTrigger, harness.SettingsStore.Load().Shortcuts.Bindings.Single().Trigger);
    }

    [Fact]
    public async Task ShortcutDispatcher_AudioCues_PlayExpectedMappingOnlyWhenEnabledAndAudioCuesEnabled()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.SidetoneToggle);
        ShortcutBinding[] allBindings =
        [
            new(ShortcutAction.ToggleMicMute, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M)),
            new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V)),
            new(ShortcutAction.ToggleSidetone, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.S)),
            new(ShortcutAction.ToggleEqBypass, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.E)),
            new(ShortcutAction.ToggleRnNoise, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.N)),
            new(ShortcutAction.ToggleSpatialAudio, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F9)),
        ];

        // AudioCuesEnabled = false -> zero cues.
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            AudioCuesEnabled = false,
            Bindings = allBindings,
        });
        await harness.MainViewModel.InitializeAsync();

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, false));
        Assert.Empty(harness.AudioCues.Played);

        // Reset mic mute to unmuted, enable AudioCuesEnabled = true.
        harness.Endpoints.CaptureMuted = false;
        harness.CustomKeybinds.IsAudioCuesEnabled = true;
        Assert.True(harness.SettingsStore.Load().Shortcuts.AudioCuesEnabled);

        // ToggleMicMute: mute -> Deactivated, unmute -> Activated.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));

        // PushToMuteMic: press -> Deactivated, release -> Activated.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, false));

        // ToggleSidetone: false -> true (Activated), true -> false (Deactivated).
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, true));

        // ToggleEqBypass: false -> true (Deactivated), true -> false (Activated).
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));

        // ToggleRnNoise: false -> true (Activated), true -> false (Deactivated).
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleRnNoise, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleRnNoise, true));

        // ToggleSpatialAudio: Off -> WindowsSonic (Activated), WindowsSonic -> Off (Deactivated).
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));

        ShortcutCueKind[] expected =
        [
            ShortcutCueKind.Deactivated, // ToggleMicMute -> muted
            ShortcutCueKind.Activated,   // ToggleMicMute -> unmuted
            ShortcutCueKind.Deactivated, // PushToMuteMic press
            ShortcutCueKind.Activated,   // PushToMuteMic release
            ShortcutCueKind.Activated,   // ToggleSidetone -> on
            ShortcutCueKind.Deactivated, // ToggleSidetone -> off
            ShortcutCueKind.Deactivated, // ToggleEqBypass -> bypassed
            ShortcutCueKind.Activated,   // ToggleEqBypass -> active
            ShortcutCueKind.Activated,   // ToggleRnNoise -> on
            ShortcutCueKind.Deactivated, // ToggleRnNoise -> off
            ShortcutCueKind.Activated,   // ToggleSpatialAudio -> WindowsSonic
            ShortcutCueKind.Deactivated, // ToggleSpatialAudio -> Off
        ];
        Assert.Equal(expected, harness.AudioCues.Played);

        // Enabled = false while AudioCuesEnabled = true -> zero cues.
        harness.AudioCues.Played.Clear();
        harness.CustomKeybinds.IsShortcutsEnabled = false;
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        Assert.Empty(harness.AudioCues.Played);
    }

    [Fact]
    public async Task ShortcutDispatcher_ToggleSidetone_DoesNotPlayCueWhenUnsupported()
    {
        using var harness = new KeybindHarness(HeadsetCapabilities.BatteryStatus);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            AudioCuesEnabled = true,
            Bindings = [new(ShortcutAction.ToggleSidetone, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.S))],
        });
        await harness.MainViewModel.InitializeAsync();

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, true));
        Assert.Empty(harness.AudioCues.Played);
    }

    [Fact]
    public void AudioCueSynthesis_ProducesGentle80msFadedDistinctPcm_AndNoOpIsSafe()
    {
        NoOpShortcutAudioCueService.Instance.PlayCue(ShortcutCueKind.Activated);
        NoOpShortcutAudioCueService.Instance.PlayCue(ShortcutCueKind.Deactivated);

        byte[] activated = WindowsShortcutAudioCueService.SynthesizeCuePcm(ShortcutCueKind.Activated);
        byte[] deactivated = WindowsShortcutAudioCueService.SynthesizeCuePcm(ShortcutCueKind.Deactivated);

        // 80 ms at 48 kHz mono 16-bit PCM = 3840 samples = 7680 bytes.
        int expectedBytes = (WindowsShortcutAudioCueService.SampleRate * 80 / 1000) * sizeof(short);
        Assert.Equal(expectedBytes, activated.Length);
        Assert.Equal(expectedBytes, deactivated.Length);
        Assert.False(activated.SequenceEqual(deactivated));

        // Edges must start and end at 0 amplitude (click-free fade envelope).
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(activated.AsSpan(0, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(activated.AsSpan(activated.Length - 2, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(deactivated.AsSpan(0, 2)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(deactivated.AsSpan(deactivated.Length - 2, 2)));

        // Peak amplitude must stay gentle (~0.12 full scale, well below jarring levels).
        short maxSample = 0;
        for (int i = 0; i < activated.Length; i += sizeof(short))
        {
            short sample = Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(activated.AsSpan(i, sizeof(short))));
            if (sample > maxSample)
            {
                maxSample = sample;
            }
        }

        Assert.InRange(maxSample, 2000, 5000);
    }

    private sealed class KeybindHarness : IDisposable
    {
        private readonly string _tempDir;

        public KeybindHarness(HeadsetCapabilities capabilities)
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "UngenuityTests", $"CustomKeybinds_{Guid.NewGuid():N}");
            SettingsStore = new JsonAppSettingsStore(Path.Combine(_tempDir, "settings.json"));
            FakeService = new FakeGlobalShortcutService();
            AudioCues = new RecordingAudioCueService();
            Endpoints = new FakeAudioEndpointService();
            Spatial = new FakeSpatialAudioService();
            Dsp = new FakeDspConfigWriter();
            Prereqs = new FakePrerequisitesChecker();
            SyncDispatch = new SyncUiDispatcher();
            ProfileStore = new FakeProfileStore();
            Driver = new FakeHeadsetDriver(capabilities);

            var applier = new ProfileApplierService(Dsp, Spatial, Prereqs);
            var audioEq = new AudioEqViewModel(Endpoints, applier, SyncDispatch, TimeSpan.Zero);
            var spatialVm = new SpatialAudioViewModel(new FakeFileDialogService());
            var micVm = new MicrophoneViewModel(Endpoints, applier, SyncDispatch, new FakePeakMeterTimer(), TimeSpan.Zero);
            var diagVm = new DeviceDiagnosticsViewModel(Prereqs, Dsp, new FakePlatformShell(), applier, SyncDispatch, TimeSpan.Zero, appSettingsStore: SettingsStore);

            MainViewModel = new MainViewModel(
                Driver,
                ProfileStore,
                Endpoints,
                applier,
                SyncDispatch,
                audioEq,
                spatialVm,
                micVm,
                diagVm,
                appSettingsStore: SettingsStore,
                globalShortcutService: FakeService,
                shortcutAudioCueService: AudioCues)
            {
                MicrophoneTabIndex = 2,
            };
        }

        public JsonAppSettingsStore SettingsStore { get; }
        public FakeGlobalShortcutService FakeService { get; }
        public RecordingAudioCueService AudioCues { get; }
        public FakeAudioEndpointService Endpoints { get; }
        public FakeSpatialAudioService Spatial { get; }
        public FakeDspConfigWriter Dsp { get; }
        public FakePrerequisitesChecker Prereqs { get; }
        public SyncUiDispatcher SyncDispatch { get; }
        public FakeProfileStore ProfileStore { get; }
        public FakeHeadsetDriver Driver { get; }
        public MainViewModel MainViewModel { get; }
        public ShortcutDispatcher Dispatcher => MainViewModel.Shortcuts;
        public CustomKeybindsViewModel CustomKeybinds => MainViewModel.CustomKeybinds;

        public void Dispose()
        {
            MainViewModel.Dispose();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
    }

    private sealed class RecordingAudioCueService : IShortcutAudioCueService
    {
        public List<ShortcutCueKind> Played { get; } = [];

        public void PlayCue(ShortcutCueKind cue) => Played.Add(cue);
    }

    private sealed class FakeGlobalShortcutService : IGlobalShortcutService
    {
        public bool IsSupported => true;
        public bool IsEnabled { get; private set; }
        public IReadOnlyList<ShortcutBinding> ConfiguredBindings { get; private set; } = [];
        public Func<CancellationToken, Task<ShortcutTrigger?>>? CaptureHandler { get; set; }
        public event EventHandler<ShortcutTriggeredEventArgs>? ShortcutTriggered;

        public void UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings)
        {
            IsEnabled = enabled;
            ConfiguredBindings = [.. bindings];
        }

        public Task<ShortcutTrigger?> CaptureNextTriggerAsync(CancellationToken cancellationToken = default)
        {
            if (CaptureHandler is not null)
            {
                return CaptureHandler(cancellationToken);
            }

            return Task.FromResult<ShortcutTrigger?>(null);
        }

        public void Raise(ShortcutAction action, bool isPressed) =>
            ShortcutTriggered?.Invoke(this, new ShortcutTriggeredEventArgs(action, isPressed));
    }

    private sealed class FakeAudioEndpointService : IAudioEndpointService
    {
        public bool CaptureMuted { get; set; }
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged { add { } remove { } }
        public event EventHandler? EndpointsChanged { add { } remove { } }
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(1.0f);
        public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(CaptureMuted);
        public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) { CaptureMuted = muted; return Task.CompletedTask; }
        public Task<bool?> GetCaptureMuteAsync(CancellationToken cancellationToken = default) => Task.FromResult<bool?>(CaptureMuted);
        public Task SetCaptureMuteAsync(bool muted, CancellationToken cancellationToken = default) { CaptureMuted = muted; return Task.CompletedTask; }
        public float GetPeakLevel(string endpointId) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class FakeSpatialAudioService : ISpatialAudioService
    {
        public SpatialMode LastSetMode { get; private set; }
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(LastSetMode);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
        {
            LastSetMode = mode;
            return Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        }
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off, SpatialMode.WindowsSonic, SpatialMode.DtsHeadphoneX, SpatialMode.HeSuVi]);
    }

    private sealed class FakeDspConfigWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eqProfile, SpatialMode spatialMode = SpatialMode.Off, string? heSuViWavPath = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakePrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(true, @"C:\APO", true, true, @"C:\APO\rnnoise.dll", true, @"C:\svv.exe", []);
    }

    private sealed class SyncUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class FakeFileDialogService : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class FakePeakMeterTimer : IPeakMeterTimer
    {
        public bool IsRunning { get; private set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Dispose() { }
    }

    private sealed class FakePlatformShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class FakeProfileStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles = [.. UserProfile.CreateDefaultProfiles()];
        private string? _activeId = "flat";

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserProfile>>(_profiles.AsReadOnly());

        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)));

        public Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default)
        {
            int idx = _profiles.FindIndex(p => p.Id == profile.Id);
            if (idx >= 0) _profiles[idx] = profile; else _profiles.Add(profile);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default)
        {
            _profiles.RemoveAll(p => p.Id == profileId);
            return Task.CompletedTask;
        }

        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_activeId);

        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
        {
            _activeId = profileId;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHeadsetDriver(HeadsetCapabilities capabilities) : IHeadsetDriver, ISidetoneControl
    {
        private int _sidetoneLevel = 50;
        public string DisplayName => "Fake Headset";
        public HeadsetCapabilities Capabilities => capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public bool IsConnected => true;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool LastSidetoneEnabled { get; private set; }
        public event EventHandler<bool>? ConnectionChanged { add { } remove { } }
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged { add { } remove { } }
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(LastSidetoneEnabled);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default) { LastSidetoneEnabled = enabled; return Task.CompletedTask; }
        public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) => Task.FromResult(_sidetoneLevel);
        public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default) { _sidetoneLevel = level; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
