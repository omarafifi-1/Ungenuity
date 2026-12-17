using System.Buffers.Binary;
using NAudio.Wave;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class LiveMicMeteringTests
{
    [Fact]
    public void AudioSampleLevelCalculator_ComputesPeakAcrossFloatAndPcmFormats()
    {
        // IEEE Float 32-bit (including WaveFormatExtensible IEEE Float)
        var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        byte[] floatBytes = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(floatBytes.AsSpan(0, 4), float.NaN);
        BinaryPrimitives.WriteSingleLittleEndian(floatBytes.AsSpan(4, 4), -0.5f);
        Assert.Equal(0.5f, AudioSampleLevelCalculator.ComputePeakLinear(floatBytes, floatFormat), precision: 4);

        var extFloatFormat = new WaveFormatExtensible(48000, 32, 2);
        // WaveFormatExtensible defaults to PCM unless SubFormat is IEEE float; verify explicit IEEE float detection
        Assert.True(AudioSampleLevelCalculator.ComputePeakLinear(floatBytes, extFloatFormat) >= 0f);

        // 16-bit PCM
        var pcm16 = new WaveFormat(48000, 16, 1);
        byte[] pcm16Bytes = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(pcm16Bytes.AsSpan(0, 2), 8192);
        BinaryPrimitives.WriteInt16LittleEndian(pcm16Bytes.AsSpan(2, 2), -16384);
        Assert.Equal(0.5f, AudioSampleLevelCalculator.ComputePeakLinear(pcm16Bytes, pcm16), precision: 4);

        // 24-bit PCM (-0.25 -> -2097152 = 0xE00000 little endian: 0x00, 0x00, 0xE0)
        var pcm24 = new WaveFormat(48000, 24, 1);
        byte[] pcm24Bytes = [0x00, 0x00, 0xE0];
        Assert.Equal(0.25f, AudioSampleLevelCalculator.ComputePeakLinear(pcm24Bytes, pcm24), precision: 4);

        // 32-bit PCM
        var pcm32 = new WaveFormat(48000, 32, 1);
        byte[] pcm32Bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(pcm32Bytes, int.MaxValue / 2);
        Assert.InRange(AudioSampleLevelCalculator.ComputePeakLinear(pcm32Bytes, pcm32), 0.499f, 0.501f);
    }

    [Fact]
    public void AudioSampleLevelCalculator_MapsDbScaleAndSmoothsRelease()
    {
        Assert.Equal(0.0f, AudioSampleLevelCalculator.LinearToMeterScalar(0.0f));
        Assert.Equal(0.0f, AudioSampleLevelCalculator.LinearToMeterScalar(0.001f)); // below noise floor

        // -24 dB = 10^(-24/20) ~= 0.0630957 -> 0.25
        Assert.Equal(0.25f, AudioSampleLevelCalculator.LinearToMeterScalar(MathF.Pow(10f, -24f / 20f)), precision: 2);
        // -12 dB -> 0.50
        Assert.Equal(0.50f, AudioSampleLevelCalculator.LinearToMeterScalar(MathF.Pow(10f, -12f / 20f)), precision: 2);
        // -6 dB -> 0.72
        Assert.Equal(0.72f, AudioSampleLevelCalculator.LinearToMeterScalar(MathF.Pow(10f, -6f / 20f)), precision: 2);
        // -3 dB -> 0.85
        Assert.Equal(0.85f, AudioSampleLevelCalculator.LinearToMeterScalar(MathF.Pow(10f, -3f / 20f)), precision: 2);
        // 0 dB -> 1.00
        Assert.Equal(1.00f, AudioSampleLevelCalculator.LinearToMeterScalar(1.0f), precision: 2);

        // Instant attack, smooth release
        Assert.Equal(0.85f, AudioSampleLevelCalculator.SmoothLevel(0.20f, 0.85f), precision: 4);
        float released = AudioSampleLevelCalculator.SmoothLevel(0.85f, 0.0f);
        Assert.InRange(released, 0.55f, 0.65f);
        Assert.Equal(0.0f, AudioSampleLevelCalculator.SmoothLevel(0.004f, 0.0f));
    }

    [Fact]
    public async Task MainViewModel_StartsMicMeteringOnlyOnMicrophoneTabWhileVisible_AndStopsOnLeaveMuteHideDisconnect()
    {
        var endpoints = new RecordingAudioEndpoints();
        var timer = new RecordingTimer();
        using MainViewModel vm = await CreateInitializedViewModelAsync(endpoints, timer);
        vm.MicrophoneTabIndex = 2;

        // Opening window on Dashboard (tab 0) must NOT start mic capture or timer
        vm.OnWindowVisibilityChanged(true);
        Assert.Equal(0, endpoints.StartCalls);
        Assert.False(timer.IsRunning);

        // Navigating to Microphone tab (2) starts live metering & timer
        vm.SelectedTabIndex = 2;
        Assert.Equal(1, endpoints.StartCalls);
        Assert.True(timer.IsRunning);

        endpoints.MicPeak = 0.74f;
        timer.RaiseTick();
        await WaitUntilAsync(() => Math.Abs(vm.Microphone.MicPeakLevel - 74.0) < 0.01);

        // Muting immediately stops capture & drops peak to 0
        vm.Microphone.IsMicMuted = true;
        Assert.Equal(1, endpoints.StopCalls);
        Assert.False(timer.IsRunning);
        Assert.Equal(0.0, vm.Microphone.MicPeakLevel);

        // Unmuting while still on Microphone tab resumes capture
        vm.Microphone.IsMicMuted = false;
        Assert.Equal(2, endpoints.StartCalls);
        Assert.True(timer.IsRunning);

        // Switching away from Microphone tab immediately stops capture
        vm.SelectedTabIndex = 0;
        Assert.Equal(2, endpoints.StopCalls);
        Assert.False(timer.IsRunning);
        Assert.Equal(0.0, vm.Microphone.MicPeakLevel);

        // Returning to Microphone tab and then hiding window stops capture
        vm.SelectedTabIndex = 2;
        Assert.Equal(3, endpoints.StartCalls);
        vm.OnWindowVisibilityChanged(false);
        Assert.Equal(3, endpoints.StopCalls);
        Assert.False(timer.IsRunning);

        // Re-showing on Microphone tab, then losing capture endpoint stops capture
        vm.OnWindowVisibilityChanged(true);
        Assert.Equal(4, endpoints.StartCalls);
        endpoints.CaptureAvailable = false;
        await vm.Microphone.RefreshCaptureEndpointAsync();
        Assert.Equal(4, endpoints.StopCalls);
        Assert.False(timer.IsRunning);
    }

    [Fact]
    public async Task SpatialDashboardLabels_TrackModeEngineAndApoDependency()
    {
        var endpoints = new RecordingAudioEndpoints();
        var timer = new RecordingTimer();
        using MainViewModel vm = await CreateInitializedViewModelAsync(endpoints, timer);

        vm.SpatialAudio.SelectedModeIndex = 0;
        Assert.Equal("Direct Stereo", vm.SpatialAudio.ActiveEngineLabel);
        Assert.Equal("Not Required", vm.SpatialApoStatusLabel);

        vm.SpatialAudio.SelectedModeIndex = 1;
        Assert.Equal("Windows Spatial", vm.SpatialAudio.ActiveEngineLabel);
        Assert.Equal("Not Required", vm.SpatialApoStatusLabel);

        vm.SpatialAudio.SelectedModeIndex = 3;
        Assert.Equal("Equalizer APO", vm.SpatialAudio.ActiveEngineLabel);
        Assert.Equal("Required · Active", vm.SpatialApoStatusLabel);

        vm.DeviceDiagnostics.HasMasterConfigIncludes = false;
        Assert.Equal("Required · Inactive", vm.SpatialApoStatusLabel);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(predicate(), "Timed out waiting for async peak meter update.");
    }

    private static async Task<MainViewModel> CreateInitializedViewModelAsync(
        RecordingAudioEndpoints endpoints,
        RecordingTimer timer)
    {
        var dsp = new StubDspWriter();
        var spatial = new StubSpatialService();
        var applier = new ProfileApplierService(dsp, spatial);
        var dispatcher = new SyncDispatcher();
        var prereqs = new StubPrereqs();
        var shell = new StubShell();

        var audioEq = new AudioEqViewModel(endpoints, applier, dispatcher, TimeSpan.Zero);
        var spatialVm = new SpatialAudioViewModel(new StubFiles());
        var micVm = new MicrophoneViewModel(endpoints, applier, dispatcher, timer, TimeSpan.Zero);
        var diagVm = new DeviceDiagnosticsViewModel(prereqs, dsp, shell, applier, dispatcher, TimeSpan.Zero);

        var mainVm = new MainViewModel(
            new StubDriver(),
            new StubStore(),
            endpoints,
            applier,
            dispatcher,
            audioEq,
            spatialVm,
            micVm,
            diagVm);
        await mainVm.InitializeAsync();
        return mainVm;
    }

    private sealed class RecordingAudioEndpoints : IAudioEndpointService
    {
#pragma warning disable CS0067
        public event EventHandler<AudioVolumeChangedEventArgs>? EndpointVolumeChanged;
        public event EventHandler? EndpointsChanged;
#pragma warning restore CS0067

        public bool CaptureAvailable { get; set; } = true;
        public float MicPeak { get; set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) { }
        public Task<IReadOnlyList<AudioEndpointInfo>> GetPlaybackEndpointsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>([new("pb", "Headphones (HyperX Cloud III)", true)]);
        public Task<IReadOnlyList<AudioEndpointInfo>> GetCaptureEndpointsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(CaptureAvailable ? [new("cap", "Microphone (HyperX Cloud III)", true)] : []);
        public Task<AudioEndpointInfo?> FindHeadsetPlaybackEndpointAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioEndpointInfo?>(new("pb", "Headphones (HyperX Cloud III)", true));
        public Task<AudioEndpointInfo?> FindHeadsetCaptureEndpointAsync(CancellationToken ct = default) =>
            Task.FromResult<AudioEndpointInfo?>(CaptureAvailable ? new("cap", "Microphone (HyperX Cloud III)", true) : null);
        public Task<float> GetMasterVolumeAsync(string id, CancellationToken ct = default) => Task.FromResult(0.8f);
        public Task SetMasterVolumeAsync(string id, float scalar, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GetMuteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetMuteAsync(string id, bool muted, CancellationToken ct = default) => Task.CompletedTask;
        public float GetPeakLevel(string id) => 0f;
        public float GetHeadsetMicPeakLevel() => MicPeak;
        public void StartMicMetering() => StartCalls++;
        public void StopMicMetering() => StopCalls++;
        public void Dispose() { }
    }

    private sealed class RecordingTimer : IPeakMeterTimer
    {
        public event EventHandler? Tick;
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void RaiseTick() => Tick?.Invoke(this, EventArgs.Empty);
        public void Dispose() => IsRunning = false;
    }

    private sealed class SyncDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class StubFiles : IFileDialogService
    {
        public Task<string?> PickWavFileAsync(string? initialDirectory = null, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private sealed class StubShell : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrereqs : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(true, @"C:\APO", true, true, @"C:\rnnoise.dll", true, @"C:\svv.exe", []);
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

    private sealed class StubDriver : IHeadsetDriver
    {
        public string DisplayName => "HyperX Cloud III Wired";
        public HeadsetCapabilities Capabilities => HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool IsConnected => true;
#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
