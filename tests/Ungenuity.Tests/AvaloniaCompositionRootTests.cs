using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Avalonia.Services.Fallback;
using Ungenuity.Audio.Windows.Diagnostics;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Audio.Windows.Input;
using Ungenuity.Audio.Windows.Profiles;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Hardware.Hid.Drivers;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class AvaloniaCompositionRootTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"AvaloniaComposition_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FallbackCompositionRoot_InitializesMainViewModelWithoutWindowsExceptions()
    {
        string profileStorePath = Path.Combine(_tempDir, "profiles.json");
        await using ServiceProvider provider = AvaloniaCompositionRoot.BuildServiceProvider(
            forceFallbackPlatform: true,
            fallbackProfileStorePath: profileStorePath);

        Assert.IsType<DisconnectedHeadsetDriver>(provider.GetRequiredService<IHeadsetDriver>());
        Assert.IsType<NoOpAudioEndpointService>(provider.GetRequiredService<IAudioEndpointService>());
        Assert.IsType<NoOpDspConfigWriter>(provider.GetRequiredService<IDspConfigWriter>());
        Assert.IsType<NoOpSpatialAudioService>(provider.GetRequiredService<ISpatialAudioService>());
        Assert.IsType<NoOpAudioPrerequisitesChecker>(provider.GetRequiredService<IAudioPrerequisitesChecker>());
        Assert.IsType<NoOpGlobalShortcutService>(provider.GetRequiredService<IGlobalShortcutService>());
        Assert.Same(NoOpShortcutAudioCueService.Instance, provider.GetRequiredService<IShortcutAudioCueService>());
        Assert.IsType<FallbackJsonProfileStore>(provider.GetRequiredService<IProfileStore>());

        var shell = provider.GetRequiredService<IPlatformShellService>();
        Assert.False(shell.SupportsLaunchOnStartup);

        var mainVm = provider.GetRequiredService<MainViewModel>();
        await mainVm.InitializeAsync();

        Assert.Equal("No Headset", mainVm.DeviceDiagnostics.DeviceDisplayName);
        Assert.Equal(HeadsetConnectionState.Disconnected, mainVm.DeviceDiagnostics.ConnectionState);
        Assert.False(mainVm.DeviceDiagnostics.SupportsLaunchOnStartup);
        Assert.Equal(4, mainVm.Profiles.Count);
        Assert.NotNull(mainVm.SelectedProfile);
        Assert.NotEmpty(mainVm.DeviceDiagnostics.DiagnosticWarnings);

        // Exercising startup toggle, EQ bypass, and clipboard copy in fallback mode must not throw.
        mainVm.DeviceDiagnostics.LaunchOnWindowsStartup = true;
        mainVm.AudioEq.IsEqBypassed = true;
        await mainVm.DeviceDiagnostics.CopyHidTraceLogPathCommand.ExecuteAsync(null);
        await shell.CopyTextToClipboardAsync("test");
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

        var wiredDriver = Assert.IsType<Cloud3WiredDriver>(provider.GetRequiredService<IHeadsetDriver>());
        Assert.Same(provider.GetRequiredService<IHidTraceLogger>(), wiredDriver.TraceLogger);
        Assert.IsType<EqualizerApoConfigWriter>(provider.GetRequiredService<IDspConfigWriter>());
        Assert.IsType<WindowsAudioEndpointService>(provider.GetRequiredService<IAudioEndpointService>());
        Assert.IsType<WindowsRawInputShortcutService>(provider.GetRequiredService<IGlobalShortcutService>());
        Assert.IsType<WindowsShortcutAudioCueService>(provider.GetRequiredService<IShortcutAudioCueService>());
        Assert.IsType<SpatialAudioService>(provider.GetRequiredService<ISpatialAudioService>());
        Assert.IsType<AudioPrerequisitesChecker>(provider.GetRequiredService<IAudioPrerequisitesChecker>());
        Assert.IsType<JsonProfileStore>(provider.GetRequiredService<IProfileStore>());
        Assert.IsType<ProfileApplierService>(provider.GetRequiredService<IProfileApplierService>());
        Assert.True(provider.GetRequiredService<IPlatformShellService>().SupportsLaunchOnStartup);
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }

    [Fact]
    public void CommandLineOptions_ParsesGalleryAndHidTraceFlags()
    {
        AvaloniaCommandLineOptions empty = AvaloniaCommandLineOptions.Parse([]);
        Assert.False(empty.ShowDesignGallery);
        Assert.False(empty.EnableHidTrace);

        AvaloniaCommandLineOptions gallery = AvaloniaCommandLineOptions.Parse(["--GALLERY"]);
        Assert.True(gallery.ShowDesignGallery);
        Assert.False(gallery.EnableHidTrace);

        AvaloniaCommandLineOptions both = AvaloniaCommandLineOptions.Parse(["--hid-trace", "--gallery"]);
        Assert.True(both.ShowDesignGallery);
        Assert.True(both.EnableHidTrace);
    }
}
