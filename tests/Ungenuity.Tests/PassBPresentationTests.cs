using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class PassBPresentationTests
{
    [Fact]
    public async Task RevertProfileChangesCommand_RestoresSavedValuesAndClearsDirtyState()
    {
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III S Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel | HeadsetCapabilities.BatteryStatus,
            SidetoneGainRange.Symmetric6Db);
        using MainViewModel vm = await CreateInitializedViewModelAsync(driver);

        double originalBand0 = vm.AudioEq.Bands[0].GainDb;
        vm.AudioEq.Bands[0].GainDb = 6.5;
        vm.AudioEq.IsEqBypassed = true;
        Assert.True(vm.HasUnsavedChanges);

        await vm.RevertProfileChangesCommand.ExecuteAsync(null);

        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(originalBand0, vm.AudioEq.Bands[0].GainDb, precision: 2);
        Assert.False(vm.AudioEq.IsEqBypassed);
    }

    [Fact]
    public void ExplicitBatteryLabels_AndLowBatteryFlag_FormatUnambiguously()
    {
        var diag = CreateDiagnosticsVm();
        var wireless = new StubHeadsetDriver(
            "HyperX Cloud III Wireless",
            HeadsetCapabilities.BatteryStatus | HeadsetCapabilities.SidetoneToggle,
            SidetoneGainRange.DiscreteSteps0To5,
            HeadsetConnectionState.Connected);

        diag.UpdateDriverState(wireless);
        diag.UpdateBatteryState(88, isCharging: false);
        Assert.True(diag.ShowHeaderBatteryOrStandbyPill);
        Assert.False(diag.IsBatteryLow);
        Assert.Equal("Battery 88%", diag.ExplicitBatteryPillLabel);
        Assert.Equal("Battery 88% · Discharging", diag.ExplicitBatteryCardLabel);

        diag.UpdateBatteryState(18, isCharging: false);
        Assert.True(diag.IsBatteryLow);
        Assert.Equal("Battery Low 18%", diag.ExplicitBatteryPillLabel);
        Assert.Equal("Battery Low 18% · Discharging", diag.ExplicitBatteryCardLabel);

        diag.UpdateBatteryState(18, isCharging: true);
        Assert.False(diag.IsBatteryLow);
        Assert.Equal("Charging 18%", diag.ExplicitBatteryPillLabel);
        Assert.Equal("Charging 18%", diag.ExplicitBatteryCardLabel);

        var wired = new StubHeadsetDriver(
            "HyperX Cloud III Wired",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            SidetoneGainRange.Cloud3WiredDefault,
            HeadsetConnectionState.Connected);
        diag.UpdateDriverState(wired);
        Assert.False(diag.ShowHeaderBatteryOrStandbyPill);
    }

    [Fact]
    public void SidetoneSliderConfiguration_AdaptsToDiscreteStepsAndBipolarGainRanges()
    {
        var diag = CreateDiagnosticsVm();

        var discreteWireless = new StubHeadsetDriver(
            "HyperX Cloud III Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            SidetoneGainRange.DiscreteSteps0To5);
        diag.UpdateDriverState(discreteWireless);
        diag.SidetoneEnabled = true;
        diag.SidetoneUiPercent = 60;

        Assert.False(diag.SidetoneSliderIsBipolar);
        Assert.Equal(0.0, diag.SidetoneSliderMinimum);
        Assert.Equal(5.0, diag.SidetoneSliderMaximum);
        Assert.Equal(5, diag.SidetoneSliderDetentStepCount);
        Assert.Equal(3.0, diag.SidetoneSliderValue);
        Assert.Equal("Level 3 / 5", diag.SidetoneHeroReadout);
        Assert.Equal("3 / 5", diag.SidetoneArcCenterText);

        diag.SidetoneSliderValue = 4.0;
        Assert.Equal(80, diag.SidetoneUiPercent);
        Assert.Equal("Level 4 / 5", diag.SidetoneHeroReadout);

        diag.SidetoneEnabled = false;
        Assert.Equal("OFF", diag.SidetoneHeroReadout);
        Assert.Equal("OFF", diag.SidetoneArcCenterText);

        var bipolarHeadset = new StubHeadsetDriver(
            "HyperX Cloud III S Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            SidetoneGainRange.Symmetric6Db);
        diag.UpdateDriverState(bipolarHeadset);
        diag.SidetoneEnabled = true;
        diag.SidetoneSliderValue = 2.0;

        Assert.True(diag.SidetoneSliderIsBipolar);
        Assert.Equal(-6.0, diag.SidetoneSliderMinimum);
        Assert.Equal(6.0, diag.SidetoneSliderMaximum);
        Assert.Equal(12, diag.SidetoneSliderDetentStepCount);
        Assert.Equal("+2.0 dB", diag.SidetoneHeroReadout);
    }

    [Fact]
    public void WiredVsWirelessCapabilities_ToggleWiredHardwareInfoCard()
    {
        var diag = CreateDiagnosticsVm();

        var wired = new StubHeadsetDriver(
            "HyperX Cloud III Wired",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel | HeadsetCapabilities.HardwareMicMuteEvents,
            SidetoneGainRange.Cloud3WiredDefault);
        diag.UpdateDriverState(wired);

        Assert.False(diag.HasWirelessPowerFeatures);
        Assert.True(diag.ShowWiredHardwareInfoCard);
        Assert.Contains("Sidetone Toggle", diag.SupportedCapabilitiesList);
        Assert.Contains("Sidetone Gain Control", diag.SupportedCapabilitiesList);
        Assert.Contains("Hardware Mic Mute", diag.SupportedCapabilitiesList);

        var wireless = new StubHeadsetDriver(
            "HyperX Cloud III Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus | HeadsetCapabilities.AutoPowerOff,
            SidetoneGainRange.DiscreteSteps0To5);
        diag.UpdateDriverState(wireless);

        Assert.True(diag.HasWirelessPowerFeatures);
        Assert.False(diag.ShowWiredHardwareInfoCard);
    }

    [Fact]
    public async Task EqStatusKind_TracksApoActiveBypassedHardwareEqAndInactive()
    {
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III S Wireless",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.HardwareEq,
            SidetoneGainRange.Symmetric6Db);
        using MainViewModel vm = await CreateInitializedViewModelAsync(driver);

        Assert.Equal(EqStatusKind.ApoActive, vm.EqStatusKind);
        Assert.Equal("APO Active", vm.EqStatusLabel);

        vm.DeviceDiagnostics.HardwareEqEnabled = true;
        Assert.Equal(EqStatusKind.HardwareEq, vm.EqStatusKind);
        Assert.Equal("Hardware EQ", vm.EqStatusLabel);

        vm.AudioEq.IsEqBypassed = true;
        Assert.Equal(EqStatusKind.Bypassed, vm.EqStatusKind);
        Assert.Equal("EQ Bypassed", vm.EqStatusLabel);

        vm.AudioEq.IsEqBypassed = false;
        vm.DeviceDiagnostics.HardwareEqEnabled = false;
        vm.DeviceDiagnostics.HasMasterConfigIncludes = false;
        Assert.Equal(EqStatusKind.ApoInactive, vm.EqStatusKind);
        Assert.Equal("APO Inactive", vm.EqStatusLabel);
    }

    [Fact]
    public async Task DashboardViewModelProperties_TrackMicArcSpatialModeAndSidetoneSummary()
    {
        var driver = new StubHeadsetDriver(
            "HyperX Cloud III Wired",
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            SidetoneGainRange.Symmetric6Db);
        using MainViewModel vm = await CreateInitializedViewModelAsync(driver);

        vm.Microphone.MicVolumePercent = 82;
        vm.Microphone.MicPeakLevel = 44;
        Assert.Equal("82%", vm.Microphone.MicArcCenterText);
        Assert.Equal("INPUT", vm.Microphone.MicArcCaption);
        Assert.Equal("Mute Mic", vm.Microphone.MicMuteButtonLabel);
        Assert.Equal("44%", vm.Microphone.MicPeakDisplay);
        Assert.Equal(44.0, vm.Microphone.EffectiveMicPeakLevel);

        vm.Microphone.IsMicMuted = true;
        Assert.Equal("MUTED", vm.Microphone.MicArcCenterText);
        Assert.Equal("MUTED", vm.Microphone.MicArcCaption);
        Assert.Equal("Unmute Mic", vm.Microphone.MicMuteButtonLabel);
        Assert.Equal("MUTED", vm.Microphone.MicPeakDisplay);
        Assert.Equal(0.0, vm.Microphone.EffectiveMicPeakLevel);

        vm.SpatialAudio.SelectedModeIndex = 2;
        Assert.Equal(SpatialMode.WindowsSonic, vm.SpatialAudio.SelectedMode);
        Assert.Contains("Windows Sonic", vm.SpatialAudio.ActiveModeDescription);

        Assert.Equal("Hardware -6 to +6 dB", vm.DeviceDiagnostics.SidetoneHardwareModeSummary);
    }

    private static DeviceDiagnosticsViewModel CreateDiagnosticsVm()
    {
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        return new DeviceDiagnosticsViewModel(
            new StubPrereqs(true, true),
            dsp,
            new StubShell(),
            applier,
            new SyncDispatcher(),
            TimeSpan.Zero);
    }

    private static async Task<MainViewModel> CreateInitializedViewModelAsync(IHeadsetDriver driver)
    {
        var endpoints = new StubAudioEndpoints();
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var prereqs = new StubPrereqs(true, true);
        var shell = new StubShell();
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

    private sealed class StubShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrereqs(bool apoInstalled, bool hasIncludes) : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(apoInstalled, @"C:\APO", hasIncludes, true, @"C:\rnnoise.dll", true, @"C:\svv.exe", []);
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
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken ct = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken ct = default) => Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SpatialMode>>([]);
    }

    private sealed class StubHeadsetDriver(
        string displayName,
        HeadsetCapabilities capabilities,
        SidetoneGainRange gainRange,
        HeadsetConnectionState state = HeadsetConnectionState.Connected)
        : IHeadsetDriver, ISidetoneControl, IHardwareEqControl
    {
        public string DisplayName { get; } = displayName;
        public HeadsetCapabilities Capabilities { get; } = capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState { get; } = state;
        public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;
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
