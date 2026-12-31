using Avalonia;
using Ungenuity.App.Avalonia.Controls;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class PassCPresentationTests
{
    [Fact]
    public async Task NavigateToTabCommand_AcceptsIntAndStringIndices_AndIgnoresInvalidValues()
    {
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus,
            SidetoneGainRange.DiscreteSteps0To5,
            vendorId: 0x03F0,
            productId: 0x05B7);
        using MainViewModel vm = await CreateInitializedViewModelAsync(driver);

        vm.NavigateToTabCommand.Execute("2");
        Assert.Equal(2, vm.SelectedTabIndex);

        vm.NavigateToTabCommand.Execute(6);
        Assert.Equal(6, vm.SelectedTabIndex);

        vm.NavigateToTabCommand.Execute("99");
        Assert.Equal(6, vm.SelectedTabIndex);

        vm.NavigateToTabCommand.Execute("-1");
        Assert.Equal(6, vm.SelectedTabIndex);
    }

    [Fact]
    public async Task MicrophoneViewModel_DistinguishesLiveWindowsMuteAndHardwareMute()
    {
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III Wired",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.HardwareMicMuteEvents,
            SidetoneGainRange.Symmetric6Db);
        using MainViewModel vm = await CreateInitializedViewModelAsync(driver);

        vm.Microphone.MicVolumePercent = 84;
        vm.Microphone.RnNoiseEnabled = true;
        vm.Microphone.HighPassEnabled = true;
        vm.Microphone.HighPassHz = 95;

        Assert.Equal("84%", vm.Microphone.MicVolumeDisplay);
        Assert.Equal("Active", vm.Microphone.RnNoiseStatusLabel);
        Assert.Equal("95 Hz", vm.Microphone.HighPassStatusLabel);
        Assert.Equal("Live", vm.Microphone.MicMuteStatusLabel);
        Assert.Contains("live and unmuted", vm.Microphone.MicMuteSourceNote);

        vm.Microphone.IsMicMuted = true;
        Assert.Equal("Muted", vm.Microphone.MicMuteStatusLabel);
        Assert.Contains("system capture endpoint", vm.Microphone.MicMuteSourceNote);

        vm.Microphone.IsHardwareMicMuted = true;
        Assert.Equal("Hardware Muted", vm.Microphone.MicMuteStatusLabel);
        Assert.Contains("headset boom/button", vm.Microphone.MicMuteSourceNote);

        vm.Microphone.HighPassEnabled = false;
        Assert.Equal("Off", vm.Microphone.HighPassStatusLabel);
    }

    [Fact]
    public void SpatialAudioViewModel_FormatsModeTitlesExplanationsAndHeSuViFile()
    {
        var vm = new SpatialAudioViewModel(new StubFiles());

        Assert.Equal("Stereo / Off", vm.ActiveModeTitle);
        Assert.False(vm.ShowDashboardHeSuViFileRow);
        Assert.False(vm.HasHeSuViWavPath);

        vm.SelectedModeIndex = 1;
        Assert.Equal("DTS:X", vm.ActiveModeTitle);
        Assert.Contains("DTS Headphone:X", vm.ActiveModeSummary);
        Assert.Contains("DTS Headphone:X", vm.ActiveModeExplanation);

        vm.SelectedModeIndex = 3;
        vm.HeSuViWavPath = @"C:\Program Files\EqualizerAPO\config\HeSuVi\hrir\atmos.wav";
        Assert.Equal("HeSuVi", vm.ActiveModeTitle);
        Assert.True(vm.ShowDashboardHeSuViFileRow);
        Assert.True(vm.HasHeSuViWavPath);
        Assert.Equal("atmos.wav", vm.HeSuViWavFileName);
        Assert.Equal(@"C:\Program Files\EqualizerAPO\config\HeSuVi\hrir\atmos.wav", vm.HeSuViWavPathDisplay);
    }

    [Fact]
    public async Task DeviceDiagnosticsViewModel_FormatsVidPidPowerState_AndCopiesDiagnostics()
    {
        var shell = new RecordingShell();
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel | HeadsetCapabilities.BatteryStatus,
            SidetoneGainRange.DiscreteSteps0To5,
            vendorId: 0x03F0,
            productId: 0x05B7);

        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var diag = new DeviceDiagnosticsViewModel(
            new StubPrereqs(apoInstalled: true, hasIncludes: true),
            dsp,
            shell,
            applier,
            dispatcher,
            TimeSpan.Zero);

        diag.RefreshDiagnostics();
        diag.UpdateDriverState(driver);
        diag.UpdateBatteryState(82, isCharging: false);

        Assert.Equal("03F0:05B7", diag.UsbVidPidDisplay);
        Assert.Equal("Discharging · 82%", diag.PowerStateDisplay);
        Assert.True(diag.IsDspPipelineReady);
        Assert.False(diag.IsDspPipelineInactive);

        diag.UpdateBatteryState(82, isCharging: true);
        Assert.Equal("Charging · 82%", diag.PowerStateDisplay);

        await diag.CopyDiagnosticsCommand.ExecuteAsync(null);
        Assert.NotNull(shell.LastCopiedText);
        Assert.Contains("HyperX Cloud III Wireless", shell.LastCopiedText);
        Assert.Contains("03F0:05B7", shell.LastCopiedText);
        Assert.Contains("Connected", shell.LastCopiedText);
        Assert.Contains("Sidetone Toggle", shell.LastCopiedText);
    }

    [Fact]
    public void DeviceDiagnosticsViewModel_OpenExternalConfigurator_LaunchesWhenExecutableExists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ungenuity-apo-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string configurator = Path.Combine(tempDir, "DeviceSelector.exe");
        File.WriteAllText(configurator, string.Empty);

        try
        {
            var shell = new RecordingShell();
            var dsp = new StubDspWriter();
            var applier = new ProfileApplierService(dsp, new StubSpatialService());
            (string Title, string Message, bool IsError)? reportedStatus = null;
            var diag = new DeviceDiagnosticsViewModel(
                new StubPrereqs(apoInstalled: true, hasIncludes: true, apoPath: tempDir),
                dsp,
                shell,
                applier,
                new SyncDispatcher(),
                TimeSpan.Zero,
                backendTools: new FakeBackendTools(configurator))
            {
                StatusReporter = (title, message, isError) => reportedStatus = (title, message, isError),
            };

            diag.RefreshDiagnostics();
            Assert.True(diag.CanOpenExternalConfigurator);

            diag.OpenExternalConfiguratorCommand.Execute(null);
            Assert.Equal(configurator, shell.LastLaunchedFile);
            Assert.Equal(("Equalizer APO Launched", "Opened DeviceSelector.exe.", false), reportedStatus);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SpatialAudioViewModel_DynamicallyFiltersAvailableModesAndBackendCopy()
    {
        var spatial = new StubSpatialService { Modes = [SpatialMode.Off, SpatialMode.HeSuVi] };
        var vm = new SpatialAudioViewModel(new StubFiles(), spatial)
        {
            DspBackendName = "PipeWire",
        };

        await vm.RefreshAvailableModesAsync();

        Assert.Equal([SpatialMode.Off, SpatialMode.HeSuVi], vm.AvailableModes);
        Assert.False(vm.IsDtsAvailable);
        Assert.False(vm.IsWindowsSonicAvailable);
        Assert.True(vm.IsHeSuViAvailable);
        Assert.False(vm.HasSystemSpatialModes);
        Assert.DoesNotContain("Windows Spatial Sound", vm.ModeSelectionDescription);
        Assert.Contains("PipeWire", vm.ModeSelectionDescription);

        vm.SelectedModeIndex = 1;
        Assert.Equal(SpatialMode.HeSuVi, vm.SelectedMode);
        Assert.Equal("PipeWire", vm.ActiveEngineLabel);
        Assert.DoesNotContain("Windows Spatial Sound", vm.ActiveModeExplanation);
        Assert.Contains("PipeWire", vm.ActiveModeExplanation);

        spatial.Modes = [SpatialMode.Off];
        await vm.RefreshAvailableModesAsync();
        Assert.Equal([SpatialMode.Off], vm.AvailableModes);
        Assert.Equal(-1, vm.SelectedModeIndex);
    }

    [Fact]
    public async Task AudioEqAndMicrophoneViewModels_CatchAudioBackendExceptionAndReportError()
    {
        var endpoints = new FailingAudioEndpoints();
        var dsp = new StubDspWriter();
        var applier = new ProfileApplierService(dsp, new StubSpatialService());
        var dispatcher = new SyncDispatcher();

        string? eqErrorTitle = null;
        string? micErrorTitle = null;

        using var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero)
        {
            StatusReporter = (title, _, isError) =>
            {
                if (isError)
                {
                    eqErrorTitle = title;
                }
            },
        };

        using var mic = new MicrophoneViewModel(endpoints, applier, dispatcher, new StubTimer(), TimeSpan.Zero)
        {
            StatusReporter = (title, _, isError) =>
            {
                if (isError)
                {
                    micErrorTitle = title;
                }
            },
        };

        endpoints.PlaybackEndpoint = new AudioEndpointInfo("pb-1", "Headset Out", true);
        endpoints.CaptureEndpoint = new AudioEndpointInfo("cap-1", "Headset Mic", true);

        await audioEq.RefreshPlaybackEndpointAsync();
        await mic.RefreshCaptureEndpointAsync();

        endpoints.ThrowOnWrite = new AudioBackendException("Audio endpoint unavailable", unchecked((int)0x88890004));

        audioEq.PlaybackVolumePercent = 42;
        mic.MicVolumePercent = 64;
        DateTime errorDeadline = DateTime.UtcNow.AddSeconds(2);
        while ((eqErrorTitle is null || micErrorTitle is null) && DateTime.UtcNow < errorDeadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal("Playback Volume Error", eqErrorTitle);
        Assert.Equal("Microphone Volume Error", micErrorTitle);
    }

    [Fact]
    public void MicLevelMeterControl_AndReadOnlyControls_BehaveDeterministically()
    {
        var meter = new MicLevelMeterControl
        {
            Level = 65.0,
            IsMuted = false,
        };

        var trackRect = new Rect(0, 0, 200, 18);
        Assert.Equal(0.0, meter.LevelToX(0.0, trackRect), precision: 3);
        Assert.Equal(100.0, meter.LevelToX(50.0, trackRect), precision: 3);
        Assert.Equal(200.0, meter.LevelToX(100.0, trackRect), precision: 3);
        Assert.Equal(65.0, meter.EffectivePeakHoldLevel, precision: 3);

        meter.Level = 30.0;
        Assert.True(meter.EffectivePeakHoldLevel >= 65.0 - 3.5);

        meter.PeakHoldLevel = 88.0;
        Assert.Equal(88.0, meter.EffectivePeakHoldLevel, precision: 3);

        meter.IsMuted = true;
        Assert.Equal(0.0, meter.EffectivePeakHoldLevel, precision: 3);

        var eqCurve = new EqCurveControl { IsReadOnly = true };
        var arcGauge = new ArcGaugeControl { IsReadOnly = true };
        Assert.True(eqCurve.IsReadOnly);
        Assert.True(arcGauge.IsReadOnly);
    }

    private static async Task<MainViewModel> CreateInitializedViewModelAsync(IHeadsetDriver driver)
    {
        var endpoints = new StubAudioEndpoints();
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var prereqs = new StubPrereqs(true, true);
        var shell = new RecordingShell();
        var timer = new StubTimer();

        var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
        var spatialVm = new SpatialAudioViewModel(new StubFiles());
        var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero);
        var diagVm = new DeviceDiagnosticsViewModel(prereqs, dsp, shell, applier, dispatcher, TimeSpan.Zero);

        var mainVm = new MainViewModel(driver, new StubStore(), endpoints, applier, dispatcher, audioEq, spatialVm, micVm, diagVm);
        await mainVm.InitializeAsync();
        return mainVm;
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class StubTimer : IPeakMeterTimer
    {
#pragma warning disable CS0067
        public event EventHandler? Tick;
#pragma warning restore CS0067
        public bool IsRunning => false;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class StubFiles : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> PickExecutableFileAsync(string executableFilterName, string? initialDirectory = null, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private sealed class RecordingShell : IPlatformShellService
    {
        public string? LastCopiedText { get; private set; }
        public string? LastLaunchedFile { get; private set; }
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }

        public Task CopyTextToClipboardAsync(string text, CancellationToken cancellationToken = default)
        {
            LastCopiedText = text;
            return Task.CompletedTask;
        }

        public bool TryLaunchExternalFile(string filePath)
        {
            LastLaunchedFile = filePath;
            return true;
        }
    }

    private sealed class FakeBackendTools(string configuratorPath) : IAudioBackendToolsService
    {
        public string? DspBackendInstallUrl => null;
        public string? InstallDspBackendLabel => null;
        public bool SupportsExternalConfigurator => true;
        public string ExternalConfiguratorLabel => "Open Configurator";
        public string? ResolveExternalConfiguratorPath(string? dspBackendPath) => configuratorPath;
        public bool SupportsSpatialToolInstall => false;
        public string? SpatialToolExecutableFileName => null;
        public string? GetSuggestedSpatialToolSearchDirectory(string? currentSpatialToolPath) => null;
        public AudioBackendToolResult InstallSpatialTool(string selectedSourcePath) =>
            new(false, "Unsupported", "Unsupported", IsError: false);
    }

    private sealed class FailingAudioEndpoints : IAudioEndpointService
    {
        public AudioEndpointInfo? PlaybackEndpoint { get; set; }
        public AudioEndpointInfo? CaptureEndpoint { get; set; }
        public Exception? ThrowOnWrite { get; set; }
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(PlaybackEndpoint is null ? [] : [PlaybackEndpoint]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(CaptureEndpoint is null ? [] : [CaptureEndpoint]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken ct = default) => Task.FromResult(PlaybackEndpoint);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken ct = default) => Task.FromResult(CaptureEndpoint);
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken ct = default) => Task.FromResult(0.5f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken ct = default) => ThrowOnWrite is not null ? Task.FromException(ThrowOnWrite) : Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken ct = default) => ThrowOnWrite is not null ? Task.FromException(ThrowOnWrite) : Task.CompletedTask;
        public float GetPeakLevel(string id) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class StubPrereqs(bool apoInstalled, bool hasIncludes, string apoPath = @"C:\APO") : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new("Equalizer APO", apoInstalled, apoPath, hasIncludes, true, @"C:\rnnoise.dll", true, @"C:\svv.exe", [])
        {
            DspBackendShortName = "APO",
        };
    }

    private sealed class StubStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles = [.. UserProfile.CreateDefaultProfiles()];
        private string? _activeId = "competitive-fps";

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UserProfile>>(_profiles);
        public Task<UserProfile?> LoadAsync(string id, CancellationToken ct = default) => Task.FromResult(_profiles.FirstOrDefault(p => p.Id == id));
        public Task SaveAsync(UserProfile profile, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetActiveProfileIdAsync(CancellationToken ct = default) => Task.FromResult(_activeId);
        public Task SetActiveProfileIdAsync(string? id, CancellationToken ct = default) { _activeId = id; return Task.CompletedTask; }
    }

    private sealed class StubAudioEndpoints : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken ct = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken ct = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken ct = default) => Task.FromResult(0.8f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public float GetPeakLevel(string id) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eq, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eq, SpatialMode spatial = SpatialMode.Off, string? wav = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings mic, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubSpatialService : ISpatialAudioService
    {
        public IReadOnlyList<SpatialMode> Modes { get; set; } =
            [SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi];
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken ct = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken ct = default) => Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken ct = default) => Task.FromResult(Modes);
    }

    private sealed class StubHeadsetDriver(
        string displayName,
        HeadsetCapabilities capabilities,
        SidetoneGainRange gainRange,
        HeadsetConnectionState state = HeadsetConnectionState.Connected,
        ushort? vendorId = 0x03F0,
        ushort? productId = 0x089D)
        : IHeadsetDriver, ISidetoneControl, IHardwareEqControl
    {
        public string DisplayName { get; } = displayName;
        public HeadsetCapabilities Capabilities { get; } = capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState { get; } = state;
        public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;
        public ushort? VendorId { get; } = vendorId;
        public ushort? ProductId { get; } = productId;
        public SidetoneGainRange SidetoneGainRange { get; } = gainRange;

#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067

        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetSidetoneEnabledAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> GetSidetoneLevelAsync(CancellationToken ct = default) => Task.FromResult(50);
        public Task SetSidetoneLevelAsync(int level, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool?> GetHardwareEqEnabledAsync(CancellationToken ct = default) => Task.FromResult<bool?>(false);
        public Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
