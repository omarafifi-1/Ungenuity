using System.ComponentModel;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests;

public sealed class SpatialAudioServiceTests
{
    [Fact]
    public void ResolveExecutablePath_FollowsDocumentedPrecedenceOrder()
    {
        string configured = @"C:\custom\SoundVolumeView.exe";
        string installerTools = Path.Combine(@"C:\app", "Tools", "SoundVolumeView", "SoundVolumeView.exe");
        string appTools = Path.Combine(@"C:\app", "Tools", "SoundVolumeView.exe");
        string appRoot = Path.Combine(@"C:\app", "SoundVolumeView.exe");
        string localTools = Path.Combine(@"C:\local", "Ungenuity", "tools", "SoundVolumeView.exe");
        string pathExe = Path.Combine(@"C:\tools-in-path", "SoundVolumeView.exe");

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            configured,
            installerTools,
            appTools,
            appRoot,
            localTools,
            pathExe,
        };

        var service1 = CreateService(existing, configured);
        Assert.Equal(configured, service1.ResolveExecutablePath());

        existing.Remove(configured);
        Assert.Equal(installerTools, CreateService(existing, configured).ResolveExecutablePath());

        existing.Remove(installerTools);
        Assert.Equal(appTools, CreateService(existing, configured).ResolveExecutablePath());

        existing.Remove(appTools);
        Assert.Equal(appRoot, CreateService(existing, configured).ResolveExecutablePath());

        existing.Remove(appRoot);
        Assert.Equal(localTools, CreateService(existing, configured).ResolveExecutablePath());

        existing.Remove(localTools);
        Assert.Equal(pathExe, CreateService(existing, configured).ResolveExecutablePath());

        existing.Remove(pathExe);
        Assert.Null(CreateService(existing, configured).ResolveExecutablePath());
    }

    [Fact]
    public void ResolveExecutablePath_DefaultAppBaseDirectory_ChecksInstallerToolsSoundVolumeViewBeforeFallbacks()
    {
        string configured = @"C:\custom\SoundVolumeView.exe";
        string installerTools = Path.Combine(AppContext.BaseDirectory, "Tools", "SoundVolumeView", "SoundVolumeView.exe");
        string appTools = Path.Combine(AppContext.BaseDirectory, "Tools", "SoundVolumeView.exe");
        string appRoot = Path.Combine(AppContext.BaseDirectory, "SoundVolumeView.exe");

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            configured,
            installerTools,
            appTools,
            appRoot,
        };

        var withCustom = new SpatialAudioService(
            processRunner: new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty)),
            configuredExecutablePath: configured,
            appBaseDirectory: null,
            localAppDataDirectory: @"C:\missing-local",
            pathEnvironmentVariable: string.Empty,
            fileExists: existing.Contains);
        Assert.Equal(configured, withCustom.ResolveExecutablePath());

        var zeroConfig = new SpatialAudioService(
            processRunner: new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty)),
            configuredExecutablePath: null,
            appBaseDirectory: null,
            localAppDataDirectory: @"C:\missing-local",
            pathEnvironmentVariable: string.Empty,
            fileExists: existing.Contains);
        Assert.Equal(installerTools, zeroConfig.ResolveExecutablePath());

        existing.Remove(installerTools);
        Assert.Equal(appTools, zeroConfig.ResolveExecutablePath());

        existing.Remove(appTools);
        Assert.Equal(appRoot, zeroConfig.ResolveExecutablePath());
    }

    [Theory]
    [InlineData(SpatialMode.DtsHeadphoneX, "DTS Headphone:X")]
    [InlineData(SpatialMode.WindowsSonic, "{b53d940c-b846-4831-9f76-d102b9b725a0}")]
    [InlineData(SpatialMode.Off, "")]
    [InlineData(SpatialMode.HeSuVi, "")]
    public async Task SetModeAsync_InvokesSoundVolumeViewWithExactArguments(SpatialMode mode, string expectedFormat)
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: exePath,
            fileExists: p => string.Equals(p, exePath, StringComparison.OrdinalIgnoreCase));

        SpatialSwitchResult result = await service.SetModeAsync(mode);

        Assert.True(result.Succeeded);
        Assert.Equal(mode, result.RequestedMode);
        Assert.Equal(exePath, result.ExecutablePath);
        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(mode, await service.GetActiveModeAsync());

        var call = Assert.Single(runner.Calls);
        Assert.Equal(exePath, call.FileName);
        Assert.Equal(["/SetSpatial", SpatialAudioService.DefaultDeviceId, expectedFormat], call.Arguments);
    }

    [Fact]
    public async Task SetModeAsync_SupportsCustomDeviceIdOverride()
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";
        string customDeviceId = @"Custom Headset\Device\Speakers\Render";
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: exePath,
            deviceId: customDeviceId,
            fileExists: _ => true);

        SpatialSwitchResult result = await service.SetModeAsync(SpatialMode.WindowsSonic);

        Assert.True(result.Succeeded);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(["/SetSpatial", customDeviceId, "{b53d940c-b846-4831-9f76-d102b9b725a0}"], call.Arguments);
    }

    [Fact]
    public async Task SetModeAsync_WhenBinaryMissing_ReturnsStructuredFailureWithoutThrowing()
    {
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: @"C:\missing\SoundVolumeView.exe",
            appBaseDirectory: @"C:\missing-app",
            localAppDataDirectory: @"C:\missing-local",
            pathEnvironmentVariable: string.Empty,
            fileExists: _ => false);

        SpatialSwitchResult result = await service.SetModeAsync(SpatialMode.DtsHeadphoneX);

        Assert.False(result.Succeeded);
        Assert.Null(result.ExecutablePath);
        Assert.Null(result.ExitCode);
        Assert.NotNull(result.ErrorMessage);
        Assert.Empty(runner.Calls);
        Assert.Equal(SpatialMode.Off, await service.GetActiveModeAsync());

        IReadOnlyList<SpatialMode> available = await service.GetAvailableModesAsync();
        Assert.Equal([SpatialMode.Off, SpatialMode.HeSuVi], available);
    }

    [Fact]
    public async Task SetModeAsync_WhenProcessFailsOrThrows_ReturnsStructuredFailure()
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";

        var nonZeroRunner = new FakeProcessRunner(_ => new ProcessExecutionResult(5, string.Empty, "Access denied"));
        var service = new SpatialAudioService(
            processRunner: nonZeroRunner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        await service.SetModeAsync(SpatialMode.Off);
        SpatialSwitchResult nonZeroResult = await service.SetModeAsync(SpatialMode.DtsHeadphoneX);

        Assert.False(nonZeroResult.Succeeded);
        Assert.Equal(5, nonZeroResult.ExitCode);
        Assert.Contains("Access denied", nonZeroResult.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(SpatialMode.Off, await service.GetActiveModeAsync());

        var throwingRunner = new FakeProcessRunner(_ => throw new Win32Exception("Blocked by policy"));
        var throwingService = new SpatialAudioService(
            processRunner: throwingRunner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        SpatialSwitchResult exceptionResult = await throwingService.SetModeAsync(SpatialMode.WindowsSonic);
        Assert.False(exceptionResult.Succeeded);
        Assert.Contains("Blocked by policy", exceptionResult.ErrorMessage, StringComparison.Ordinal);

        var timeoutRunner = new FakeProcessRunner(_ => throw new TimeoutException("Process timed out after 10 seconds."));
        var timeoutService = new SpatialAudioService(
            processRunner: timeoutRunner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        SpatialSwitchResult timeoutResult = await timeoutService.SetModeAsync(SpatialMode.DtsHeadphoneX);
        Assert.False(timeoutResult.Succeeded);
        Assert.Contains("timed out", timeoutResult.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetAudioTarget_UpdatesSpatialDeviceIdDynamically()
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        var wirelessTarget = new HeadsetAudioTarget(
            EndpointNameToken: "HyperX Cloud III S Wireless",
            PlaybackApoDeviceScope: "Headphones HyperX Cloud III S Wireless",
            CaptureApoDeviceScope: "Microphone HyperX Cloud III S Wireless",
            SpatialDeviceId: @"HyperX Cloud III S Wireless\Device\Headphones\Render");

        service.SetAudioTarget(wirelessTarget);
        SpatialSwitchResult result = await service.SetModeAsync(SpatialMode.DtsHeadphoneX);

        Assert.True(result.Succeeded);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(["/SetSpatial", wirelessTarget.SpatialDeviceId, "DTS Headphone:X"], call.Arguments);
    }

    [Fact]
    public async Task SetResolvedPlaybackEndpoint_PrefersFullMmDeviceIdAndFallsBackToTargetSpatialDeviceId()
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        service.SetAudioTarget(HeadsetAudioTarget.Cloud3SWireless);

        // Non-MMDevice ID or null falls back to Cloud3SWireless.SpatialDeviceId ("...\Device\Speakers\Render").
        service.SetResolvedPlaybackEndpoint(new AudioEndpointInfo("pb-1", "Speakers (HyperX Cloud III S Wireless)", true));
        await service.SetModeAsync(SpatialMode.WindowsSonic);
        Assert.Equal(
            ["/SetSpatial", HeadsetAudioTarget.Cloud3SWireless.SpatialDeviceId, "{b53d940c-b846-4831-9f76-d102b9b725a0}"],
            runner.Calls.Last().Arguments);

        // Live Windows MMDevice ID overrides fallback and passes full ID to SoundVolumeView.exe.
        const string mmDeviceId = "{0.0.0.00000000}.{2b61f443-350a-4a04-869f-c318b3878296}";
        service.SetResolvedPlaybackEndpoint(new AudioEndpointInfo(
            mmDeviceId,
            "Gaming Audio (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless"));
        await service.SetModeAsync(SpatialMode.DtsHeadphoneX);
        Assert.Equal(["/SetSpatial", mmDeviceId, "DTS Headphone:X"], runner.Calls.Last().Arguments);

        // Switching target clears stale resolved MMDevice ID.
        service.SetAudioTarget(HeadsetAudioTarget.Cloud3Wired);
        Assert.Equal(HeadsetAudioTarget.Cloud3Wired.SpatialDeviceId, service.DeviceId);
    }

    [Fact]
    public async Task SetResolvedPlaybackEndpoint_WithCloudAlphaWirelessMmDeviceId_PassesMmDeviceIdAndWindowsSonicGuid()
    {
        string exePath = @"C:\app\Tools\SoundVolumeView.exe";
        var runner = new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty));
        var service = new SpatialAudioService(
            processRunner: runner,
            configuredExecutablePath: exePath,
            fileExists: _ => true);

        const string mmDeviceId = "{0.0.0.00000000}.{7c3b1e90-12ab-45cd-8ef0-998877665544}";
        service.SetAudioTarget(HeadsetAudioTarget.CloudAlphaWireless);
        service.SetResolvedPlaybackEndpoint(new AudioEndpointInfo(
            mmDeviceId,
            "Høyttalere (HyperX Cloud Alpha Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless"));

        SpatialSwitchResult result = await service.SetModeAsync(SpatialMode.WindowsSonic);

        Assert.True(result.Succeeded);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(["/SetSpatial", mmDeviceId, SpatialAudioService.WindowsSonicFormat], call.Arguments);
    }

    private static SpatialAudioService CreateService(HashSet<string> existingFiles, string configuredPath) =>
        new(
            processRunner: new FakeProcessRunner(_ => new ProcessExecutionResult(0, string.Empty, string.Empty)),
            configuredExecutablePath: configuredPath,
            appBaseDirectory: @"C:\app",
            localAppDataDirectory: @"C:\local",
            pathEnvironmentVariable: @"C:\windows\system32;""C:\tools-in-path""",
            fileExists: existingFiles.Contains);

    private sealed class FakeProcessRunner(Func<IReadOnlyList<string>, ProcessExecutionResult> handler) : IProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public Task<ProcessExecutionResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments));
            return Task.FromResult(handler(arguments));
        }
    }
}
