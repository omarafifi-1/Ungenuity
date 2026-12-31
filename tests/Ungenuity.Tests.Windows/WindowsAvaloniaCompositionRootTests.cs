using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Avalonia.Services.Fallback;
using Ungenuity.Audio.Windows.Diagnostics;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Audio.Windows.Input;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Hardware.Hid.Protocols;
using Ungenuity.Hardware.Hid.Registry;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests.Windows;

public sealed class WindowsAvaloniaCompositionRootTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"WinAvaloniaComposition_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WindowsCompositionRoot_ResolvesLiveDriversAudioAndProfileStore()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using ServiceProvider provider = AvaloniaCompositionRoot.BuildServiceProvider(
            forceFallbackPlatform: false);

        Assert.IsType<DisconnectedHeadsetDriver>(provider.GetRequiredService<IHeadsetDriver>());
        var registry = provider.GetRequiredService<HeadsetDriverRegistry>();
        await using IHeadsetDriver createdWired = registry.CreateDriver(
            Cloud3WiredPacketBuilder.VendorId,
            Cloud3WiredPacketBuilder.ProductId);
        var wiredDriver = Assert.IsType<Cloud3WiredDriver>(createdWired);
        Assert.Same(provider.GetRequiredService<IHidTraceLogger>(), wiredDriver.TraceLogger);

        await using IHeadsetDriver createdCloud2Hp = registry.CreateDriver(
            Cloud2WirelessHpProtocol.VendorId,
            Cloud2WirelessHpProtocol.ProductId);
        var cloud2HpDriver = Assert.IsType<Cloud2WirelessHpDriver>(createdCloud2Hp);
        Assert.Same(provider.GetRequiredService<IHidTraceLogger>(), cloud2HpDriver.TraceLogger);
        Assert.IsType<EqualizerApoConfigWriter>(provider.GetRequiredService<IDspConfigWriter>());
        Assert.IsType<WindowsAudioEndpointService>(provider.GetRequiredService<IAudioEndpointService>());
        Assert.IsType<WindowsRawInputShortcutService>(provider.GetRequiredService<IGlobalShortcutService>());
        Assert.IsType<WindowsShortcutAudioCueService>(provider.GetRequiredService<IShortcutAudioCueService>());
        Assert.IsType<SpatialAudioService>(provider.GetRequiredService<ISpatialAudioService>());
        Assert.IsType<AudioPrerequisitesChecker>(provider.GetRequiredService<IAudioPrerequisitesChecker>());
        Assert.IsType<WindowsAudioBackendToolsService>(provider.GetRequiredService<IAudioBackendToolsService>());
        Assert.IsType<JsonProfileStore>(provider.GetRequiredService<IProfileStore>());
        Assert.IsType<ProfileApplierService>(provider.GetRequiredService<IProfileApplierService>());
        Assert.True(provider.GetRequiredService<IPlatformShellService>().SupportsLaunchOnStartup);
        Assert.False(provider.GetRequiredService<DeviceDiagnosticsViewModel>().IsUiScaleSupported);
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }

    [Fact]
    public async Task WindowsCompositionRoot_FallbackMode_DisablesStartupIntegration()
    {
        string profileStorePath = Path.Combine(_tempDir, "profiles.json");
        await using ServiceProvider provider = AvaloniaCompositionRoot.BuildServiceProvider(
            forceFallbackPlatform: true,
            fallbackProfileStorePath: profileStorePath);

        Assert.IsType<JsonProfileStore>(provider.GetRequiredService<IProfileStore>());
        Assert.False(provider.GetRequiredService<IPlatformShellService>().SupportsLaunchOnStartup);

        var liveShell = new AvaloniaPlatformShellService(static () => null, enableStartupIntegration: true);
        Assert.True(liveShell.SupportsLaunchOnStartup);

        var disabledShell = new AvaloniaPlatformShellService(static () => null, enableStartupIntegration: false);
        Assert.False(disabledShell.SupportsLaunchOnStartup);
    }
}
