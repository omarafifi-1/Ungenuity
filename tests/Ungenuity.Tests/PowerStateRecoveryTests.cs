using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class PowerStateRecoveryTests
{
    [Fact]
    public void DeviceDiagnosticsViewModel_RaisesPowerStateDisplayPropertyChangedAcrossFullReconnectLifecycle()
    {
        var diag = CreateDiagnosticsVm();
        var changedProps = new List<string>();
        diag.PropertyChanged += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                changedProps.Add(e.PropertyName);
            }
        };

        var driver = new FakeWirelessDriver(HeadsetConnectionState.Connected);
        diag.UpdateDriverState(driver);
        Assert.Equal("Reading...", diag.PowerStateDisplay);

        changedProps.Clear();
        diag.UpdateBatteryState(80, isCharging: false);
        Assert.Equal("Discharging · 80%", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);

        // Standby clears battery reading
        changedProps.Clear();
        driver.SetState(HeadsetConnectionState.Standby);
        diag.UpdateDriverState(driver);
        Assert.Equal("Standby", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);

        // Reconnect without battery yet -> Reading...
        changedProps.Clear();
        driver.SetState(HeadsetConnectionState.Connected);
        diag.UpdateDriverState(driver);
        Assert.Equal("Reading...", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);

        // Battery level arrives alone (e.g., 51%) -> must update PowerStateDisplay immediately (NOT stuck on Reading...)
        changedProps.Clear();
        diag.UpdateBatteryLevel(51);
        Assert.Equal("Discharging · 51%", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);

        // Charging status changes -> PowerStateDisplay notifies and updates
        changedProps.Clear();
        diag.UpdateBatteryState(51, isCharging: true);
        Assert.Equal("Charging · 51%", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);

        // Low battery discharging -> PowerStateDisplay notifies and updates
        changedProps.Clear();
        diag.UpdateBatteryState(15, isCharging: false);
        Assert.Equal("Low Battery · 15%", diag.PowerStateDisplay);
        Assert.Contains(nameof(DeviceDiagnosticsViewModel.PowerStateDisplay), changedProps);
    }

    [Fact]
    public async Task MainViewModel_InBandStandbyToConnected_RecoversPowerStateEvenIfOneBatteryQueryThrows()
    {
        var driver = new FakeWirelessDriver(HeadsetConnectionState.Connected)
        {
            BatteryPercentToReturn = 80,
            IsChargingToReturn = false,
        };

        using MainViewModel vm = await CreateMainVmAsync(driver);
        Assert.Equal("Discharging · 80%", vm.DeviceDiagnostics.PowerStateDisplay);

        // Go Standby (Bluetooth mode)
        driver.SetState(HeadsetConnectionState.Standby);
        Assert.Equal("Standby", vm.DeviceDiagnostics.PowerStateDisplay);

        // Reconnect to 2.4 GHz Adapter mode with battery=51 and IsChargingAsync throwing transiently
        driver.BatteryPercentToReturn = 51;
        driver.ThrowOnIsCharging = true;
        driver.SetState(HeadsetConnectionState.Connected);

        await WaitUntilAsync(() => vm.DeviceDiagnostics.HasBatteryReading && vm.DeviceDiagnostics.BatteryPercent == 51);
        Assert.Equal("Discharging · 51%", vm.DeviceDiagnostics.PowerStateDisplay);
        Assert.NotEqual("Reading...", vm.DeviceDiagnostics.PowerStateDisplay);

        // Now charging status updates to true
        driver.ThrowOnIsCharging = false;
        driver.RaiseBatteryStatus(new BatteryStatus(51, true));
        Assert.Equal("Charging · 51%", vm.DeviceDiagnostics.PowerStateDisplay);
    }

    private static DeviceDiagnosticsViewModel CreateDiagnosticsVm()
    {
        var dsp = new StubDspWriter();
        var applier = new ProfileApplierService(dsp, new StubSpatialService());
        return new DeviceDiagnosticsViewModel(
            new StubPrereqs(),
            dsp,
            new StubShell(),
            applier,
            new SyncDispatcher(),
            TimeSpan.Zero);
    }

    private static async Task<MainViewModel> CreateMainVmAsync(IHeadsetDriver driver)
    {
        var endpoints = new StubAudioEndpoints();
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var prereqs = new StubPrereqs();
        var shell = new StubShell();
        var timer = new StubTimer();

        var vm = new MainViewModel(
            driver,
            new StubProfileStore(),
            endpoints,
            applier,
            dispatcher,
            new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero),
            new SpatialAudioViewModel(new StubFileDialog()),
            new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero),
            new DeviceDiagnosticsViewModel(prereqs, dsp, shell, applier, dispatcher, TimeSpan.Zero));
        await vm.InitializeAsync();
        return vm;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(condition(), "Timed out waiting for expected condition.");
    }

    private sealed class FakeWirelessDriver(HeadsetConnectionState initialState)
        : IHeadsetDriver, IBatteryMonitor
    {
        public string DisplayName => "HyperX Cloud III S Wireless";
        public HeadsetCapabilities Capabilities => HeadsetCapabilities.BatteryStatus | HeadsetCapabilities.HardwareEq;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3SWireless;
        public HeadsetConnectionState ConnectionState { get; private set; } = initialState;
        public bool IsConnected => ConnectionState == HeadsetConnectionState.Connected;
        public int BatteryPercentToReturn { get; set; } = 80;
        public bool IsChargingToReturn { get; set; }
        public bool ThrowOnIsCharging { get; set; }

        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning disable CS0067
        public event EventHandler<int>? BatteryLevelChanged;
#pragma warning restore CS0067
        public event EventHandler<BatteryStatus>? BatteryStatusChanged;

        public void SetState(HeadsetConnectionState next)
        {
            ConnectionState = next;
            ConnectionChanged?.Invoke(this, next == HeadsetConnectionState.Connected);
            ConnectionStateChanged?.Invoke(this, next);
        }

        public void RaiseBatteryStatus(BatteryStatus status) => BatteryStatusChanged?.Invoke(this, status);

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> GetBatteryPercentAsync(CancellationToken cancellationToken = default) => Task.FromResult(BatteryPercentToReturn);
        public Task<bool> IsChargingAsync(CancellationToken cancellationToken = default) =>
            ThrowOnIsCharging
                ? Task.FromException<bool>(new InvalidOperationException("Transient charging read failure"))
                : Task.FromResult(IsChargingToReturn);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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

    private sealed class StubFileDialog : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> PickExecutableFileAsync(string executableFilterName, string? initialDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class StubShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrereqs : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(true, @"C:\APO", true, true, @"C:\APO\rnnoise.dll", true, @"C:\svv.exe", []);
    }

    private sealed class StubDspWriter : IDspConfigWriter
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint) { }
        public void EnsureMasterConfigIncludes() { }
        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyPlaybackAsync(EqProfile eqProfile, SpatialMode spatialMode = SpatialMode.Off, string? heSuViWavPath = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubSpatialService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default) => Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off]);
    }

    private sealed class StubAudioEndpoints : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) => Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(0.5f);
        public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public float GetPeakLevel(string endpointId) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
    }

    private sealed class StubProfileStore : IProfileStore
    {
        private readonly IReadOnlyList<UserProfile> _profiles = UserProfile.CreateDefaultProfiles();
        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(_profiles);
        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) => Task.FromResult<UserProfile?>(null);
        public Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("flat");
        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
