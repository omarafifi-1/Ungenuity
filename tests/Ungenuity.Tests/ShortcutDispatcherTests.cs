using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Core.Models.Shortcuts;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class ShortcutDispatcherTests
{
    [Fact]
    public async Task AllSixActions_ExecuteExpectedBehavior_AndIgnoreReleaseOnToggleActions()
    {
        using var harness = new ShortcutHarness(HeadsetCapabilities.SidetoneToggle);
        ShortcutBinding[] allBindings =
        [
            new(ShortcutAction.ToggleMicMute, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.M)),
            new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V)),
            new(ShortcutAction.ToggleSidetone, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.S)),
            new(ShortcutAction.ToggleEqBypass, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.E)),
            new(ShortcutAction.ToggleRnNoise, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.N)),
            new(ShortcutAction.ToggleSpatialAudio, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F9)),
        ];

        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings = allBindings,
        });
        await harness.MainViewModel.InitializeAsync();

        // ToggleMicMute: press toggles false -> true -> false; release is ignored.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));
        Assert.True(harness.Endpoints.CaptureMuted);
        Assert.True(harness.MainViewModel.Microphone.IsMicMuted);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, false));
        Assert.True(harness.Endpoints.CaptureMuted);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));
        Assert.False(harness.Endpoints.CaptureMuted);

        // PushToMuteMic when initially unmuted: false -> true -> false.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, true));
        Assert.True(harness.Endpoints.CaptureMuted);
        Assert.True(harness.MainViewModel.Microphone.IsMicMuted);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, false));
        Assert.False(harness.Endpoints.CaptureMuted);
        Assert.False(harness.MainViewModel.Microphone.IsMicMuted);

        // ToggleSidetone (capability enabled).
        bool initialSidetone = harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled;
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, true));
        Assert.Equal(!initialSidetone, harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, false));
        Assert.Equal(!initialSidetone, harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled);

        // ToggleEqBypass.
        Assert.False(harness.MainViewModel.AudioEq.IsEqBypassed);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        Assert.True(harness.MainViewModel.AudioEq.IsEqBypassed);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, false));
        Assert.True(harness.MainViewModel.AudioEq.IsEqBypassed);

        // ToggleRnNoise.
        Assert.False(harness.MainViewModel.Microphone.RnNoiseEnabled);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleRnNoise, true));
        Assert.True(harness.MainViewModel.Microphone.RnNoiseEnabled);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleRnNoise, false));
        Assert.True(harness.MainViewModel.Microphone.RnNoiseEnabled);

        // ToggleSpatialAudio defaults Off -> WindowsSonic -> Off.
        Assert.Equal(SpatialMode.Off, harness.MainViewModel.SpatialAudio.SelectedMode);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));
        Assert.Equal(SpatialMode.WindowsSonic, harness.MainViewModel.SpatialAudio.SelectedMode);
        Assert.Equal(SpatialMode.WindowsSonic, harness.Spatial.LastSetMode);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));
        Assert.Equal(SpatialMode.Off, harness.MainViewModel.SpatialAudio.SelectedMode);
        Assert.Equal(SpatialMode.Off, harness.Spatial.LastSetMode);

        // When user switches to DtsHeadphoneX, toggling remembers it.
        await harness.MainViewModel.SpatialAudio.SelectModeCommand.ExecuteAsync(SpatialMode.DtsHeadphoneX);
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));
        Assert.Equal(SpatialMode.Off, harness.MainViewModel.SpatialAudio.SelectedMode);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSpatialAudio, true));
        Assert.Equal(SpatialMode.DtsHeadphoneX, harness.MainViewModel.SpatialAudio.SelectedMode);
    }

    [Fact]
    public async Task PushToMuteMic_WhenInitiallyMuted_RemainsMutedAfterRelease()
    {
        using var harness = new ShortcutHarness(HeadsetCapabilities.None);
        harness.Endpoints.CaptureMuted = true;
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings = [new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.MouseButton, ShortcutKey.MouseX1))],
        });
        await harness.MainViewModel.InitializeAsync();

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, true));
        Assert.True(harness.Endpoints.CaptureMuted);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, false));
        Assert.True(harness.Endpoints.CaptureMuted);
        Assert.True(harness.MainViewModel.Microphone.IsMicMuted);
    }

    [Fact]
    public async Task ToggleSidetone_IsNoOp_WhenCapabilityIsAbsent()
    {
        using var harness = new ShortcutHarness(HeadsetCapabilities.BatteryStatus);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings = [new(ShortcutAction.ToggleSidetone, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.S))],
        });
        await harness.MainViewModel.InitializeAsync();

        bool before = harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled;
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleSidetone, true));
        Assert.Equal(before, harness.MainViewModel.DeviceDiagnostics.SidetoneEnabled);
    }

    [Fact]
    public async Task UnboundOrDisabledBindings_AreNoOps()
    {
        using var harness = new ShortcutHarness(HeadsetCapabilities.SidetoneToggle);
        harness.MainViewModel.Shortcuts.UpdateSettings(new ShortcutSettings
        {
            Enabled = true,
            Bindings =
            [
                new(ShortcutAction.ToggleEqBypass, null, IsEnabled: true),
                new(ShortcutAction.ToggleRnNoise, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.N), IsEnabled: false),
            ],
        });
        await harness.MainViewModel.InitializeAsync();

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleRnNoise, true));
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleMicMute, true));

        Assert.False(harness.MainViewModel.AudioEq.IsEqBypassed);
        Assert.False(harness.MainViewModel.Microphone.RnNoiseEnabled);
        Assert.False(harness.Endpoints.CaptureMuted);
    }

    [Fact]
    public async Task MasterToggle_OffBlocksExecutionAndReleasesHold_PreservesBindings_AndOnRestoresThem()
    {
        using var harness = new ShortcutHarness(HeadsetCapabilities.SidetoneToggle);
        ShortcutBinding[] bindings =
        [
            new(ShortcutAction.PushToMuteMic, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.V)),
            new(ShortcutAction.ToggleEqBypass, new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.E)),
        ];

        harness.SettingsStore.Save(new AppSettings
        {
            Shortcuts = new ShortcutSettings
            {
                Enabled = true,
                Bindings = bindings,
            },
        });
        harness.ReloadShortcutsFromStore();
        await harness.MainViewModel.InitializeAsync();

        Assert.True(harness.MainViewModel.IsShortcutsEnabled);
        Assert.True(harness.FakeService.IsEnabled);
        Assert.Equal(2, harness.FakeService.ConfiguredBindings.Count);

        // Start a PushToMuteMic hold while enabled.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.PushToMuteMic, true));
        Assert.True(harness.Endpoints.CaptureMuted);

        // Turn master switch OFF via MainViewModel property.
        harness.MainViewModel.IsShortcutsEnabled = false;
        await WaitUntilAsync(() => !harness.Endpoints.CaptureMuted);

        Assert.False(harness.MainViewModel.IsShortcutsEnabled);
        Assert.False(harness.FakeService.IsEnabled);
        Assert.False(harness.SettingsStore.Load().Shortcuts.Enabled);
        Assert.Equal(2, harness.SettingsStore.Load().Shortcuts.Bindings.Count);
        Assert.Equal(bindings, harness.MainViewModel.Shortcuts.Bindings);
        Assert.Equal(bindings, harness.FakeService.ConfiguredBindings);

        // Triggers and capture are blocked while disabled.
        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        Assert.False(harness.MainViewModel.AudioEq.IsEqBypassed);
        Assert.Null(await harness.MainViewModel.Shortcuts.CaptureNextTriggerAsync());

        // Turn master switch back ON -> same bindings resume working.
        harness.MainViewModel.ToggleShortcutsEnabledCommand.Execute(null);
        Assert.True(harness.MainViewModel.IsShortcutsEnabled);
        Assert.True(harness.FakeService.IsEnabled);
        Assert.Equal(bindings, harness.FakeService.ConfiguredBindings);

        await harness.Dispatcher.HandleTriggerAsync(new ShortcutTriggeredEventArgs(ShortcutAction.ToggleEqBypass, true));
        Assert.True(harness.MainViewModel.AudioEq.IsEqBypassed);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 1500)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(15);
        }

        Assert.True(predicate(), $"Condition was not satisfied within {timeoutMs} ms.");
    }

    private sealed class ShortcutHarness : IDisposable
    {
        private readonly string _tempDir;

        public ShortcutHarness(HeadsetCapabilities capabilities)
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "UngenuityTests", $"ShortcutDispatcher_{Guid.NewGuid():N}");
            SettingsStore = new JsonAppSettingsStore(Path.Combine(_tempDir, "settings.json"));
            FakeService = new FakeGlobalShortcutService();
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
                globalShortcutService: FakeService);
        }

        public JsonAppSettingsStore SettingsStore { get; }
        public FakeGlobalShortcutService FakeService { get; }
        public FakeAudioEndpointService Endpoints { get; }
        public FakeSpatialAudioService Spatial { get; }
        public FakeDspConfigWriter Dsp { get; }
        public FakePrerequisitesChecker Prereqs { get; }
        public SyncUiDispatcher SyncDispatch { get; }
        public FakeProfileStore ProfileStore { get; }
        public FakeHeadsetDriver Driver { get; }
        public MainViewModel MainViewModel { get; }
        public ShortcutDispatcher Dispatcher => MainViewModel.Shortcuts;

        public void ReloadShortcutsFromStore() =>
            MainViewModel.Shortcuts.UpdateSettings(SettingsStore.Load().Shortcuts);

        public void Dispose()
        {
            MainViewModel.Dispose();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
    }

    private sealed class FakeGlobalShortcutService : IGlobalShortcutService
    {
        public bool IsSupported => true;
        public bool IsEnabled { get; private set; }
        public IReadOnlyList<ShortcutBinding> ConfiguredBindings { get; private set; } = [];
        public event EventHandler<ShortcutTriggeredEventArgs>? ShortcutTriggered;

        public void UpdateConfiguration(bool enabled, IReadOnlyList<ShortcutBinding> bindings)
        {
            IsEnabled = enabled;
            ConfiguredBindings = [.. bindings];
        }

        public Task<ShortcutTrigger?> CaptureNextTriggerAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ShortcutTrigger?>(IsEnabled ? new ShortcutTrigger(ShortcutInputKind.Keyboard, ShortcutKey.F10) : null);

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
        public ushort VendorId => 0x03F0;
        public ushort ProductId => 0x0001;
        public HeadsetCapabilities Capabilities => capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public bool IsConnected => true;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public SidetoneGainRange SidetoneGainRange => SidetoneGainRange.Cloud3WiredDefault;
        public bool LastSidetoneEnabled { get; private set; }
        public event EventHandler<bool>? ConnectionChanged { add { } remove { } }
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged { add { } remove { } }
        public event EventHandler<bool>? SidetoneEnabledChanged { add { } remove { } }
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(LastSidetoneEnabled);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default) { LastSidetoneEnabled = enabled; return Task.CompletedTask; }
        public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) => Task.FromResult(_sidetoneLevel);
        public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default) { _sidetoneLevel = level; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
