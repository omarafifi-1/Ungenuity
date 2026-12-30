using Microsoft.Extensions.DependencyInjection;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.App.Avalonia.Services.Fallback;
using Ungenuity.Audio.Linux.Diagnostics;
using Ungenuity.Audio.Linux.Dsp;
using Ungenuity.Audio.Linux.Endpoints;
using Ungenuity.Audio.Linux.Process;
using Ungenuity.Audio.Linux.Spatial;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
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
        Assert.Same(NoOpAudioBackendToolsService.Instance, provider.GetRequiredService<IAudioBackendToolsService>());
        Assert.IsType<NoOpGlobalShortcutService>(provider.GetRequiredService<IGlobalShortcutService>());
        Assert.Same(NoOpShortcutAudioCueService.Instance, provider.GetRequiredService<IShortcutAudioCueService>());
        Assert.IsType<JsonProfileStore>(provider.GetRequiredService<IProfileStore>());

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
        Assert.False(mainVm.DeviceDiagnostics.ShowInstallDspBackendButton);
        Assert.False(mainVm.DeviceDiagnostics.ShowExternalConfiguratorButton);
        Assert.False(mainVm.DeviceDiagnostics.SupportsSpatialTool);
        Assert.Equal([SpatialMode.Off], mainVm.SpatialAudio.AvailableModes);

        // Exercising startup toggle, EQ bypass, and clipboard copy in fallback mode must not throw.
        mainVm.DeviceDiagnostics.LaunchOnStartup = true;
        mainVm.AudioEq.IsEqBypassed = true;
        await mainVm.DeviceDiagnostics.CopyHidTraceLogPathCommand.ExecuteAsync(null);
        await shell.CopyTextToClipboardAsync("test");
    }

    [Fact]
    public void AvaloniaFileDialogService_ResolvesOsAwareDefaultWavDirectoryAndExecutableFilters()
    {
        var winDir = AvaloniaFileDialogService.ResolveDefaultWavDirectory(
            initialDirectory: null,
            isWindows: true,
            directoryExists: path => path.Contains("EqualizerAPO", StringComparison.OrdinalIgnoreCase),
            programFilesPath: @"C:\Program Files");
        Assert.Equal(Path.Combine(@"C:\Program Files", "EqualizerAPO", "config", "HeSuVi"), winDir);

        var linuxConfigDir = AvaloniaFileDialogService.ResolveDefaultWavDirectory(
            initialDirectory: null,
            isWindows: false,
            directoryExists: path => path.Contains("ungenuity", StringComparison.OrdinalIgnoreCase),
            xdgConfigHome: "/home/tester/.config",
            myMusicPath: "/home/tester/Music",
            userProfilePath: "/home/tester");
        Assert.Equal(Path.Combine("/home/tester/.config", "ungenuity", "hesuvi"), linuxConfigDir);

        var linuxMusicFallback = AvaloniaFileDialogService.ResolveDefaultWavDirectory(
            initialDirectory: null,
            isWindows: false,
            directoryExists: path => path == "/home/tester/Music",
            xdgConfigHome: "/home/tester/.config",
            myMusicPath: "/home/tester/Music",
            userProfilePath: "/home/tester");
        Assert.Equal("/home/tester/Music", linuxMusicFallback);

        var winTypes = AvaloniaFileDialogService.BuildExecutableFileTypes("SoundVolumeView.exe", isWindows: true);
        Assert.Contains("*.exe", winTypes[0].Patterns!);

        var linuxTypes = AvaloniaFileDialogService.BuildExecutableFileTypes("pw-cli", isWindows: false);
        Assert.DoesNotContain("*.exe", linuxTypes[0].Patterns!);
        Assert.Contains("pw-cli", linuxTypes[0].Patterns!);
        Assert.Contains("*", linuxTypes[0].Patterns!);
    }

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, false, false)]
    public void ShouldEnableStartupIntegration_ReturnsTrueOnlyForLiveWindowsOrLinux(
        bool forceFallbackPlatform,
        bool isWindows,
        bool isLinux,
        bool expected)
    {
        Assert.Equal(
            expected,
            AvaloniaCompositionRoot.ShouldEnableStartupIntegration(forceFallbackPlatform, isWindows, isLinux));
    }

    [Fact]
    public void AvaloniaPlatformShellService_SupportsLaunchOnStartup_RespectsEnableStartupIntegrationForLinuxAndFallback()
    {
        string autostartDir = Path.Combine(_tempDir, "autostart");

        var linuxLiveWithOverride = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableStartupIntegration: true,
            executablePathOverride: "/opt/ungenuity/Ungenuity",
            linuxAutostartDirectoryOverride: autostartDir,
            isLinuxOverride: true);
        Assert.True(linuxLiveWithOverride.SupportsLaunchOnStartup);

        var linuxLiveDefaultXdg = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableStartupIntegration: true,
            executablePathOverride: "/opt/ungenuity/Ungenuity",
            isLinuxOverride: true);
        Assert.True(linuxLiveDefaultXdg.SupportsLaunchOnStartup);

        var linuxFallback = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableStartupIntegration: false,
            executablePathOverride: "/opt/ungenuity/Ungenuity",
            linuxAutostartDirectoryOverride: autostartDir,
            isLinuxOverride: true);
        Assert.False(linuxFallback.SupportsLaunchOnStartup);

        var defaultFallback = new AvaloniaPlatformShellService(
            topLevelProvider: static () => null,
            enableStartupIntegration: false);
        Assert.False(defaultFallback.SupportsLaunchOnStartup);
    }

    [Fact]
    public async Task LiveCompositionRoot_OnNet10_UsesSharedJsonProfileStoreAndMatchesPlatformStartupSupport()
    {
        string profileStorePath = Path.Combine(_tempDir, "live-profiles.json");
        await using ServiceProvider provider = AvaloniaCompositionRoot.BuildServiceProvider(
            forceFallbackPlatform: false,
            fallbackProfileStorePath: profileStorePath);

        Assert.IsType<JsonProfileStore>(provider.GetRequiredService<IProfileStore>());
        Assert.Equal(
            OperatingSystem.IsLinux(),
            provider.GetRequiredService<IPlatformShellService>().SupportsLaunchOnStartup);
    }

    [Fact]
    public async Task LinuxLiveCompositionRoot_ResolvesPipeWireServicesWithoutRunningDaemon()
    {
        string profileStorePath = Path.Combine(_tempDir, "linux-live-profiles.json");
        await using ServiceProvider provider = AvaloniaCompositionRoot.BuildServiceProviderCore(
            forceFallbackPlatform: false,
            fallbackProfileStorePath: profileStorePath,
            isLinuxOverride: true);

        Assert.IsType<DisconnectedHeadsetDriver>(provider.GetRequiredService<IHeadsetDriver>());
        Assert.IsType<LinuxProcessRunner>(provider.GetRequiredService<ILinuxProcessRunner>());
        Assert.IsType<PipeWireEndpointService>(provider.GetRequiredService<IAudioEndpointService>());
        Assert.IsType<PipeWireDspConfigWriter>(provider.GetRequiredService<IDspConfigWriter>());
        Assert.IsType<PipeWireSpatialAudioService>(provider.GetRequiredService<ISpatialAudioService>());
        Assert.IsType<LinuxAudioPrerequisitesChecker>(provider.GetRequiredService<IAudioPrerequisitesChecker>());
        Assert.IsType<LinuxAudioBackendToolsService>(provider.GetRequiredService<IAudioBackendToolsService>());
        var shortcutService = Assert.IsType<NoOpGlobalShortcutService>(provider.GetRequiredService<IGlobalShortcutService>());
        Assert.False(shortcutService.IsSupported);
        Assert.False(shortcutService.IsEnabled);
        Assert.Same(NoOpShortcutAudioCueService.Instance, provider.GetRequiredService<IShortcutAudioCueService>());
        Assert.True(provider.GetRequiredService<IPlatformShellService>().SupportsLaunchOnStartup);
        Assert.NotNull(provider.GetRequiredService<MainViewModel>());
    }

    [Fact]
    public async Task LinuxLiveCompositionRoot_HidesCustomKeybindsNavAndUsesNoOpShortcutsWithoutBackgroundTasks()
    {
        string profileStorePath = Path.Combine(_tempDir, "linux-noop-shortcuts-profiles.json");
        await using ServiceProvider linuxProvider = AvaloniaCompositionRoot.BuildServiceProviderCore(
            forceFallbackPlatform: false,
            fallbackProfileStorePath: profileStorePath,
            isLinuxOverride: true);

        var shortcutService = Assert.IsType<NoOpGlobalShortcutService>(linuxProvider.GetRequiredService<IGlobalShortcutService>());
        Assert.False(shortcutService.IsSupported);
        Assert.False(shortcutService.IsEnabled);
        Assert.Same(NoOpShortcutAudioCueService.Instance, linuxProvider.GetRequiredService<IShortcutAudioCueService>());

        var linuxMainVm = linuxProvider.GetRequiredService<MainViewModel>();
        Assert.False(linuxMainVm.ShowCustomKeybindsNav);
        Assert.True(linuxMainVm.DeviceDiagnostics.IsUiScaleSupported);
        Assert.False(linuxMainVm.IsShortcutsSupported);
        Assert.False(linuxMainVm.CustomKeybinds.IsShortcutsSupported);

        linuxMainVm.NavigateToTabCommand.Execute(MainViewModel.CustomKeybindsTabIndex);
        Assert.Equal(0, linuxMainVm.SelectedTabIndex);
        linuxMainVm.NavigateToTabCommand.Execute(6);
        Assert.Equal(6, linuxMainVm.SelectedTabIndex);

        linuxMainVm.Shortcuts.Initialize();
        linuxMainVm.Shortcuts.SetEnabled(true);
        Assert.Null(await linuxMainVm.Shortcuts.CaptureNextTriggerAsync());
        Assert.False(shortcutService.IsEnabled);

        string fallbackProfileStorePath = Path.Combine(_tempDir, "non-linux-fallback-profiles.json");
        await using ServiceProvider nonLinuxFallbackProvider = AvaloniaCompositionRoot.BuildServiceProviderCore(
            forceFallbackPlatform: true,
            fallbackProfileStorePath: fallbackProfileStorePath,
            isLinuxOverride: false);

        var fallbackMainVm = nonLinuxFallbackProvider.GetRequiredService<MainViewModel>();
        Assert.True(fallbackMainVm.ShowCustomKeybindsNav);
        Assert.False(fallbackMainVm.DeviceDiagnostics.IsUiScaleSupported);
        fallbackMainVm.NavigateToTabCommand.Execute(MainViewModel.CustomKeybindsTabIndex);
        Assert.Equal(MainViewModel.CustomKeybindsTabIndex, fallbackMainVm.SelectedTabIndex);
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

    [Fact]
    public void AvaloniaPlatformShellService_CreateExternalFileStartInfo_SetsWorkingDirectoryAndUseShellExecute()
    {
        string dirPath = Path.Combine(_tempDir, "EqualizerAPO");
        Directory.CreateDirectory(dirPath);
        string exePath = Path.Combine(dirPath, "DeviceSelector.exe");
        File.WriteAllBytes(exePath, [0x01]);

        var exeStartInfo = AvaloniaPlatformShellService.CreateExternalFileStartInfo(exePath);
        Assert.Equal(Path.GetFullPath(exePath), exeStartInfo.FileName);
        Assert.Equal(Path.GetFullPath(dirPath), exeStartInfo.WorkingDirectory);
        Assert.True(exeStartInfo.UseShellExecute);

        var dirStartInfo = AvaloniaPlatformShellService.CreateExternalFileStartInfo(dirPath);
        Assert.Equal(Path.GetFullPath(dirPath), dirStartInfo.FileName);
        Assert.Equal(Path.GetFullPath(dirPath), dirStartInfo.WorkingDirectory);
        Assert.True(dirStartInfo.UseShellExecute);
    }
}
