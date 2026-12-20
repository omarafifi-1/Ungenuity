using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Diagnostics;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class HidTraceLoggerTests
{
    [Fact]
    public void FileHidTraceLogger_WhenDisabled_PerformsZeroDiskIoAndLogsWhenEnabled()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ungenuity-trace-test-{Guid.NewGuid():N}");
        string logPath = Path.Combine(tempDir, "hid-trace.log");

        try
        {
            var logger = new FileHidTraceLogger(logPath, enabled: false);
            Assert.False(logger.IsEnabled);
            Assert.Equal(Path.GetFullPath(logPath), logger.LogFilePath);

            logger.LogTx("Cloud3W", [0x66, 0x82, 0x00]);
            logger.LogRx("Cloud3W", [0x66, 0x82, 0x01]);
            logger.LogTimeout("Cloud3W", "GetBattery", TimeSpan.FromMilliseconds(900));
            logger.LogInfo("Cloud3W", "Ignored");

            Assert.False(Directory.Exists(tempDir));
            Assert.False(File.Exists(logPath));

            logger.IsEnabled = true;
            logger.LogTx("Cloud3W", [0x66, 0x82, 0x00]);
            logger.LogRx("Cloud3W", [0x66, 0x82, 0x01]);
            logger.LogTimeout("Cloud3W", "GetBattery", TimeSpan.FromMilliseconds(900));

            Assert.True(File.Exists(logPath));
            string[] lines = File.ReadAllLines(logPath);
            Assert.Equal(3, lines.Length);
            Assert.Contains("[Cloud3W] TX -> (3B) 668200", lines[0], StringComparison.Ordinal);
            Assert.Contains("[Cloud3W] RX <- (3B) 668201", lines[1], StringComparison.Ordinal);
            Assert.Contains("[Cloud3W] TIMEOUT (900 ms) GetBattery", lines[2], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void DeviceDiagnosticsViewModel_EnablingHidTraceLogging_CreatesLogFileWithImmediateSessionMarker()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ungenuity-trace-vm-{Guid.NewGuid():N}");
        string logPath = Path.Combine(tempDir, "hid-trace.log");

        try
        {
            var logger = new FileHidTraceLogger(logPath, enabled: false);
            var dspWriter = new StubDspConfigWriter();
            var applier = new ProfileApplierService(dspWriter, new StubSpatialAudioService());
            using var vm = new DeviceDiagnosticsViewModel(
                new StubPrerequisitesChecker(),
                dspWriter,
                new StubPlatformShellService(),
                applier,
                new InlineDispatcher(),
                TimeSpan.Zero,
                hidTraceLogger: logger);

            vm.UpdateDriverState(new ConnectedStubDriver());
            Assert.False(File.Exists(logPath));

            vm.HidTraceLoggingEnabled = true;

            Assert.True(logger.IsEnabled);
            Assert.True(File.Exists(logPath));
            string[] lines = File.ReadAllLines(logPath);
            Assert.Single(lines);
            Assert.Contains(
                "[Trace] INFO HID trace logging enabled (Active device: HyperX Cloud Alpha Wireless, 03F0:098D).",
                lines[0],
                StringComparison.Ordinal);

            vm.HidTraceLoggingEnabled = false;
            Assert.False(logger.IsEnabled);
            Assert.Single(File.ReadAllLines(logPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class ConnectedStubDriver : IHeadsetDriver
    {
        public string DisplayName => "HyperX Cloud Alpha Wireless";
        public HeadsetCapabilities Capabilities => HeadsetCapabilities.BatteryStatus;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.CloudAlphaWireless;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool IsConnected => true;
        public ushort? VendorId => 0x03F0;
        public ushort? ProductId => 0x098D;
#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new(true, @"C:\APO", true, true, @"C:\APO\VST\rnnoise.dll", true, @"C:\SVV.exe", []);
    }

    private sealed class StubPlatformShellService : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    }

    private sealed class StubDspConfigWriter : IDspConfigWriter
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
}
