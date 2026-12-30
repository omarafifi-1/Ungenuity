using System.Diagnostics.CodeAnalysis;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Transport;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class DisconnectedFallbackTests
{
    [Fact]
    public async Task StartupAndReconnect_WithZeroDiscoveredDevices_NeverCallsCloud3WiredConnectAndExposesNeutralState()
    {
        var transport = new RecordingHidFeatureTransport();
        await using var cloud3Wired = new Cloud3WiredDriver(transport, TimeSpan.Zero);
        var discovery = new StubDiscovery(null);
        var endpointService = new StubAudioEndpointService();
        var dspWriter = new StubDspWriter();
        var spatialService = new StubSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);
        var dispatcher = new SyncDispatcher();
        using var peakTimer = new StubPeakMeterTimer();

        using var mainVm = new MainViewModel(
            cloud3Wired,
            new InMemoryProfileStore(),
            endpointService,
            applier,
            dispatcher,
            new AudioEqViewModel(endpointService, applier, dispatcher, TimeSpan.Zero),
            new SpatialAudioViewModel(new StubFileDialogService()),
            new MicrophoneViewModel(endpointService, applier, dispatcher, peakTimer, TimeSpan.Zero),
            new DeviceDiagnosticsViewModel(new StubPrerequisitesChecker(), dspWriter, new StubShellService(), applier, dispatcher, TimeSpan.Zero),
            driverDiscovery: discovery);

        await mainVm.InitializeAsync();

        Assert.Equal(0, transport.TryOpenCalls);
        AssertNeutralDisconnectedState(mainVm);

        // Endpoint changes with zero discovered devices must also never invoke Cloud3WiredDriver.ConnectAsync().
        endpointService.RaiseEndpointsChanged();
        await Task.Delay(50);

        Assert.Equal(0, transport.TryOpenCalls);
        AssertNeutralDisconnectedState(mainVm);

        // Explicit Reconnect with zero discovered devices must never invoke Cloud3WiredDriver.ConnectAsync()
        // and must show the model-agnostic disconnected banner.
        await mainVm.DeviceDiagnostics.ReconnectHeadsetCommand.ExecuteAsync(null);

        Assert.Equal(0, transport.TryOpenCalls);
        AssertNeutralDisconnectedState(mainVm);
        Assert.True(mainVm.IsStatusBannerOpen);
        Assert.True(mainVm.IsStatusBannerError);
        Assert.Equal(MainViewModel.NoSupportedHeadsetBannerTitle, mainVm.StatusBannerTitle);
        Assert.Equal(MainViewModel.NoSupportedHeadsetBannerMessage, mainVm.StatusBannerMessage);
        AssertNoCloud3WiredLeak(mainVm.StatusBannerTitle);
        AssertNoCloud3WiredLeak(mainVm.StatusBannerMessage);
    }

    [Fact]
    public async Task ReconnectHeadset_AfterUnpluggingConnectedHeadset_TransitionsToNeutralStateAndClearsBannerOnReplug()
    {
        var connectedWireless = new FakeConnectedDriver();
        var discovery = new MutableDiscovery { Preferred = connectedWireless };
        var endpointService = new StubAudioEndpointService();
        var dspWriter = new StubDspWriter();
        var spatialService = new StubSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);
        var dispatcher = new SyncDispatcher();
        using var peakTimer = new StubPeakMeterTimer();

        using var mainVm = new MainViewModel(
            connectedWireless,
            new InMemoryProfileStore(),
            endpointService,
            applier,
            dispatcher,
            new AudioEqViewModel(endpointService, applier, dispatcher, TimeSpan.Zero),
            new SpatialAudioViewModel(new StubFileDialogService()),
            new MicrophoneViewModel(endpointService, applier, dispatcher, peakTimer, TimeSpan.Zero),
            new DeviceDiagnosticsViewModel(new StubPrerequisitesChecker(), dspWriter, new StubShellService(), applier, dispatcher, TimeSpan.Zero),
            driverDiscovery: discovery);

        await mainVm.InitializeAsync();
        Assert.Equal(HeadsetConnectionState.Connected, mainVm.DeviceDiagnostics.ConnectionState);
        Assert.True(mainVm.DeviceDiagnostics.ShowWirelessPowerCard);
        Assert.False(mainVm.DeviceDiagnostics.ShowDisconnectedHardwareCard);

        // Unplug headset and reconnect -> neutral disconnected state + banner.
        discovery.Preferred = null;
        await mainVm.DeviceDiagnostics.ReconnectHeadsetCommand.ExecuteAsync(null);

        AssertNeutralDisconnectedState(mainVm);
        Assert.True(mainVm.IsStatusBannerOpen);
        Assert.Equal(MainViewModel.NoSupportedHeadsetBannerMessage, mainVm.StatusBannerMessage);

        // Replug headset and reconnect -> restores connected state and clears disconnected banner.
        discovery.Preferred = connectedWireless;
        await mainVm.DeviceDiagnostics.ReconnectHeadsetCommand.ExecuteAsync(null);

        Assert.Equal(HeadsetConnectionState.Connected, mainVm.DeviceDiagnostics.ConnectionState);
        Assert.True(mainVm.DeviceDiagnostics.ShowWirelessPowerCard);
        Assert.False(mainVm.DeviceDiagnostics.ShowDisconnectedHardwareCard);
        Assert.False(mainVm.IsStatusBannerOpen);
    }

    private static void AssertNeutralDisconnectedState(MainViewModel mainVm)
    {
        DeviceDiagnosticsViewModel diag = mainVm.DeviceDiagnostics;

        Assert.Equal(HeadsetConnectionState.Disconnected, diag.ConnectionState);
        Assert.False(diag.IsConnected);
        Assert.Equal("No Headset", diag.DeviceDisplayName);
        Assert.Equal("No Headset Detected", diag.SidebarDeviceDisplayName);
        Assert.Equal("Not detected", diag.UsbVidPidDisplay);
        Assert.Equal("Disconnected", diag.ConnectionStatusLabel);
        Assert.Equal(HeadsetCapabilities.None, diag.Capabilities);
        Assert.Equal("No USB HID Capabilities", diag.CapabilitiesSummary);
        Assert.Equal(["No USB HID Capabilities"], diag.SupportedCapabilitiesList);
        Assert.Equal("Not Connected", diag.SidetoneHardwareModeSummary);
        Assert.False(diag.ShowWiredHardwareInfoCard);
        Assert.False(diag.ShowWirelessPowerCard);
        Assert.True(diag.ShowDisconnectedHardwareCard);
        Assert.True(diag.ShowDisconnectedNotice);

        AssertNoCloud3WiredLeak(diag.DeviceDisplayName);
        AssertNoCloud3WiredLeak(diag.SidebarDeviceDisplayName);
        AssertNoCloud3WiredLeak(diag.UsbVidPidDisplay);
        AssertNoCloud3WiredLeak(diag.CapabilitiesSummary);
        AssertNoCloud3WiredLeak(diag.BuildDiagnosticsReport());
        AssertNoCloud3WiredLeak(mainVm.TrayToolTip);
    }

    private static void AssertNoCloud3WiredLeak(string text)
    {
        Assert.DoesNotContain("Cloud III", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("03F0", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("089D", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("03CC", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0ACE", text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RecordingHidFeatureTransport : IHidFeatureTransport
    {
        public int TryOpenCalls { get; private set; }

#pragma warning disable CS0067
        public event EventHandler? DevicesChanged;
#pragma warning restore CS0067

        public bool TryOpenFeatureStream(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int expectedFeatureReportLength,
            [NotNullWhen(true)] out IHidFeatureStream? stream)
        {
            TryOpenCalls++;
            stream = null;
            return false;
        }

        public bool IsDevicePresent(
            ushort vendorId,
            ushort productId,
            ushort usagePage,
            ushort usage,
            int expectedFeatureReportLength,
            string? devicePath = null) => false;
    }

    private sealed class FakeConnectedDriver : IHeadsetDriver
    {
        private HeadsetConnectionState _state = HeadsetConnectionState.Disconnected;

        public string DisplayName => "HyperX Cloud III Wireless";
        public HeadsetCapabilities Capabilities =>
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.BatteryStatus;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wireless;
        public HeadsetConnectionState ConnectionState => _state;
        public bool IsConnected => _state == HeadsetConnectionState.Connected;
        public ushort? VendorId => 0x03F0;
        public ushort? ProductId => 0x05B7;

        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            _state = HeadsetConnectionState.Connected;
            ConnectionChanged?.Invoke(this, true);
            ConnectionStateChanged?.Invoke(this, _state);
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            _state = HeadsetConnectionState.Disconnected;
            ConnectionChanged?.Invoke(this, false);
            ConnectionStateChanged?.Invoke(this, _state);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubDiscovery(IHeadsetDriver? preferred) : IHeadsetDriverDiscovery
    {
        public IHeadsetDriver? DiscoverPreferredDriver() => preferred;
    }

    private sealed class MutableDiscovery : IHeadsetDriverDiscovery
    {
        public IHeadsetDriver? Preferred { get; set; }
        public IHeadsetDriver? DiscoverPreferredDriver() => Preferred;
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class StubPeakMeterTimer : IPeakMeterTimer
    {
#pragma warning disable CS0067
        public event EventHandler? Tick;
#pragma warning restore CS0067
        public bool IsRunning => false;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class StubFileDialogService : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class StubShellService : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(
            "Equalizer APO",
            IsDspBackendReady: true,
            DspBackendPath: @"C:\Program Files\EqualizerAPO",
            HasDspConfigLinked: true,
            IsMicNoiseSuppressionReady: true,
            MicNoiseSuppressionPluginPath: @"C:\Program Files\EqualizerAPO\VSTPlugins\rnnoise_mono.dll",
            IsSpatialToolAvailable: true,
            SpatialToolPath: @"C:\Tools\SoundVolumeView.exe",
            Warnings: []);
    }

    private sealed class StubAudioEndpointService : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
#pragma warning restore CS0067
        public event EventHandler? EndpointsChanged;

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void RaiseEndpointsChanged() => EndpointsChanged?.Invoke(this, EventArgs.Empty);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([]);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(null);
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<AudioEndpointInfo?>(null);
        public Task<float> GetMasterVolumeAsync(string endpointId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0.5f);
        public Task SetMasterVolumeAsync(string endpointId, float volumeScalar, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<bool> GetMuteAsync(string endpointId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public float GetPeakLevel(string endpointId) => 0f;
        public float GetHeadsetMicPeakLevel() => 0f;
        public void Dispose() { }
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

    private sealed class StubSpatialAudioService : ISpatialAudioService
    {
        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) { }
        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) => Task.FromResult(SpatialMode.Off);
        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SpatialSwitchResult(true, mode, ExitCode: 0));
        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>([SpatialMode.Off]);
    }

    private sealed class InMemoryProfileStore : IProfileStore
    {
        private readonly List<UserProfile> _profiles = [.. UserProfile.CreateDefaultProfiles()];
        private string? _activeId = "flat";

        public Task<IReadOnlyList<UserProfile>> LoadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserProfile>>(_profiles.ToArray());
        public Task<UserProfile?> LoadAsync(string profileId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)));
        public Task SaveAsync(UserProfile profile, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string profileId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string?> GetActiveProfileIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(_activeId);
        public Task SetActiveProfileIdAsync(string? profileId, CancellationToken cancellationToken = default)
        {
            _activeId = profileId;
            return Task.CompletedTask;
        }
    }
}
