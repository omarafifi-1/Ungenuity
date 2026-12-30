using System.Globalization;
using Ungenuity.App.Avalonia.Services;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.Tests;

public sealed class UiScaleResolverTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"UiScale_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, "Auto", null)]
    [InlineData("", "Auto", null)]
    [InlineData("   ", "Auto", null)]
    [InlineData("auto", "Auto", null)]
    [InlineData("100%", "100%", 1.0)]
    [InlineData("100", "100%", 1.0)]
    [InlineData("1.0", "100%", 1.0)]
    [InlineData("125%", "125%", 1.25)]
    [InlineData("1.25", "125%", 1.25)]
    [InlineData("150%", "150%", 1.5)]
    [InlineData("1.50", "150%", 1.5)]
    [InlineData("175%", "175%", 1.75)]
    [InlineData("1.75", "175%", 1.75)]
    [InlineData("250%", "Auto", null)]
    [InlineData("invalid", "Auto", null)]
    public void UiScaleSetting_NormalizesAndMapsExplicitFactors(
        string? raw,
        string expectedNormalized,
        double? expectedFactor)
    {
        Assert.Equal(expectedNormalized, UiScaleSetting.Normalize(raw));
        Assert.Equal(expectedFactor, UiScaleSetting.TryGetExplicitScaleFactor(raw));
    }

    [Fact]
    public void JsonAppSettingsStore_PersistsUiScaleAndDefaultsLegacyJsonToAuto()
    {
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        var store = new JsonAppSettingsStore(settingsPath);
        Assert.Equal(UiScaleSetting.Auto, store.Load().UiScale);

        store.Save(store.Load() with { UiScale = "150%" });
        Assert.Equal("150%", new JsonAppSettingsStore(settingsPath).Load().UiScale);

        string legacyPath = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(legacyPath, """{ "startMinimizedToTray": false }""");
        AppSettings legacy = new JsonAppSettingsStore(legacyPath).Load();
        Assert.False(legacy.StartMinimizedToTray);
        Assert.Equal(UiScaleSetting.Auto, legacy.UiScale);
    }

    [Fact]
    public void DeviceDiagnosticsViewModel_PersistsUiScaleAndTogglesRestartNotice()
    {
        string settingsPath = Path.Combine(_tempDir, "vm-settings.json");
        var store = new JsonAppSettingsStore(settingsPath);
        var dsp = new StubDspWriter();
        var applier = new ProfileApplierService(dsp, new StubSpatialAudioService());

        using var diag = new DeviceDiagnosticsViewModel(
            new StubPrerequisitesChecker(),
            dsp,
            new StubShellService(),
            applier,
            new SyncDispatcher(),
            TimeSpan.Zero,
            appSettingsStore: store);

        Assert.Equal(UiScaleSetting.Auto, diag.SelectedUiScaleOption.Value);
        Assert.False(diag.ShowUiScaleRestartNotice);

        diag.SelectedUiScaleOption = UiScaleSetting.ResolveOption("125%");
        Assert.True(diag.ShowUiScaleRestartNotice);
        Assert.Equal("125%", new JsonAppSettingsStore(settingsPath).Load().UiScale);

        diag.SelectedUiScaleOption = UiScaleSetting.ResolveOption("Auto");
        Assert.False(diag.ShowUiScaleRestartNotice);
        Assert.Equal("Auto", new JsonAppSettingsStore(settingsPath).Load().UiScale);
    }

    [Theory]
    [InlineData(UiScaleResolver.GlobalScaleFactorEnvVar, "1.5")]
    [InlineData(UiScaleResolver.ScreenScaleFactorsEnvVar, "DP-1=1.25;DP-2=1.5")]
    public void Resolve_RespectsExternalAvaloniaEnvironmentVariablesWithoutOverwriting(string envVar, string value)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [envVar] = value,
            ["QT_SCALE_FACTOR"] = "1.75",
        };
        var setCalls = new List<(string Name, string? Value)>();

        UiScaleResolution result = UiScaleResolver.ApplyFromSettings(
            new InMemorySettingsStore(new AppSettings { UiScale = "125%" }),
            isLinux: true,
            name => env.GetValueOrDefault(name),
            (name, val) => setCalls.Add((name, val)),
            _ => null,
            homeDirectory: "/home/tester",
            xdgConfigHome: "/home/tester/.config");

        Assert.Null(result.GlobalScaleFactor);
        Assert.Equal("ExternalEnvironment", result.Source);
        Assert.Empty(setCalls);
    }

    [Theory]
    [InlineData("100%", 1.0, "1")]
    [InlineData("125%", 1.25, "1.25")]
    [InlineData("150%", 1.5, "1.5")]
    [InlineData("175%", 1.75, "1.75")]
    public void Resolve_AppliesExplicitUiScaleDirectlyOnLinux(
        string setting,
        double expectedScale,
        string expectedEnvValue)
    {
        var setCalls = new List<(string Name, string? Value)>();

        UiScaleResolution result = UiScaleResolver.ApplyFromSettings(
            new InMemorySettingsStore(new AppSettings { UiScale = setting }),
            isLinux: true,
            _ => null,
            (name, val) => setCalls.Add((name, val)),
            _ => null,
            homeDirectory: "/home/tester",
            xdgConfigHome: "/home/tester/.config");

        Assert.Equal(expectedScale, result.GlobalScaleFactor);
        Assert.Equal("ExplicitSetting", result.Source);
        Assert.Equal([(UiScaleResolver.GlobalScaleFactorEnvVar, expectedEnvValue)], setCalls);
    }

    [Theory]
    [InlineData("Auto")]
    [InlineData("100%")]
    [InlineData("125%")]
    [InlineData("150%")]
    [InlineData("175%")]
    public void Resolve_NonLinux_ReturnsPlatformNativeAndNeverSetsEnvRegardlessOfUiScale(string setting)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["QT_SCALE_FACTOR"] = "1.5",
        };
        var setCalls = new List<(string Name, string? Value)>();

        UiScaleResolution result = UiScaleResolver.ApplyFromSettings(
            new InMemorySettingsStore(new AppSettings { UiScale = setting }),
            isLinux: false,
            name => env.GetValueOrDefault(name),
            (name, val) => setCalls.Add((name, val)),
            _ => "[KScreen]\nScaleFactor=1.5\n",
            homeDirectory: "/home/tester",
            xdgConfigHome: "/home/tester/.config");

        Assert.Null(result.GlobalScaleFactor);
        Assert.Equal("PlatformNative", result.Source);
        Assert.Empty(setCalls);
    }

    [Fact]
    public void Resolve_LinuxAuto_ParsesEnvVarsAndConfigFilesInPrecedenceOrder()
    {
        string configDir = Path.Combine("/home/tester", ".config");
        string kdePath = Path.Combine(configDir, "kdeglobals");
        string kcmFontsPath = Path.Combine(configDir, "kcmfonts");
        string xsettingsPath = Path.Combine(configDir, "xsettingsd", "xsettingsd.conf");
        string xresourcesPath = Path.Combine("/home/tester", ".Xresources");

        // 1. QT_SCALE_FACTOR takes highest precedence
        var qtRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            name => name == "QT_SCALE_FACTOR" ? "1.35" : name == "GDK_SCALE" ? "2" : null,
            _ => "[KScreen]\nScaleFactor=1.75\n",
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.35, qtRes.GlobalScaleFactor);
        Assert.Equal("QT_SCALE_FACTOR", qtRes.Source);

        // 2. QT_SCREEN_SCALE_FACTORS
        var qtScreenRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            name => name == "QT_SCREEN_SCALE_FACTORS" ? "DP-1=1;HDMI-A-1=1.5" : null,
            _ => null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.5, qtScreenRes.GlobalScaleFactor);
        Assert.Equal("QT_SCREEN_SCALE_FACTORS", qtScreenRes.Source);

        // 3. GDK_SCALE * GDK_DPI_SCALE
        var gdkComboRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            name => name switch
            {
                "GDK_SCALE" => "2",
                "GDK_DPI_SCALE" => "0.75",
                _ => null,
            },
            _ => null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.5, gdkComboRes.GlobalScaleFactor);
        Assert.Equal("GDK_SCALE*GDK_DPI_SCALE", gdkComboRes.Source);

        // 4. GDK_SCALE=1 does NOT short-circuit before kdeglobals
        var kdeScaleRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            name => name == "GDK_SCALE" ? "1" : null,
            path => path == kdePath
                ? "# comment\n[KScreen]\nScaleFactor=1.25\n[General]\nforceFontDPI=144\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.25, kdeScaleRes.GlobalScaleFactor);
        Assert.Equal("kdeglobals:ScaleFactor", kdeScaleRes.Source);

        // 5. kdeglobals ScreenScaleFactors
        var kdeScreenRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            path => path == kdePath
                ? "[KScreen]\nScreenScaleFactors=eDP-1=1.4;DP-1=1\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.4, kdeScreenRes.GlobalScaleFactor);
        Assert.Equal("kdeglobals:ScreenScaleFactors", kdeScreenRes.Source);

        // 6. kdeglobals forceFontDPI
        var kdeDpiRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            path => path == kdePath
                ? "[General]\nforceFontDPI=144\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.5, kdeDpiRes.GlobalScaleFactor);
        Assert.Equal("kdeglobals:forceFontDPI", kdeDpiRes.Source);

        // 7. kcmfonts forceFontDPI
        var kcmDpiRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            path => path == kcmFontsPath
                ? "[General]\nforceFontDPI=120\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.25, kcmDpiRes.GlobalScaleFactor);
        Assert.Equal("kcmfonts:forceFontDPI", kcmDpiRes.Source);

        // 8. xsettingsd Xft/DPI
        var xsettingsDpiRes = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            path => path == xsettingsPath
                ? "Xft/DPI 122880\nGdk/WindowScalingFactor 1\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.25, xsettingsDpiRes.GlobalScaleFactor);
        Assert.Equal("xsettingsd:Xft/DPI", xsettingsDpiRes.Source);

        // 9. Xresources Xft.dpi (ignoring comments)
        var xresResult = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            path => path == xresourcesPath
                ? "! Xft.dpi: 192\n# Xft.dpi: 168\nXft.dpi:\t144\n"
                : null,
            homeDirectory: "/home/tester",
            xdgConfigHome: configDir);
        Assert.Equal(1.5, xresResult.GlobalScaleFactor);
        Assert.Equal("Xresources:Xft.dpi", xresResult.Source);
    }

    [Theory]
    [InlineData("0.5", 1.0)]
    [InlineData("3.25", 2.0)]
    [InlineData("2.0", 2.0)]
    public void Resolve_ClampsDetectedScaleToSafeBounds(string qtScale, double expected)
    {
        UiScaleResolution result = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            name => name == "QT_SCALE_FACTOR" ? qtScale : null,
            _ => null,
            homeDirectory: "/home/tester",
            xdgConfigHome: "/home/tester/.config");

        Assert.Equal(expected, result.GlobalScaleFactor);
    }

    [Fact]
    public void Resolve_LinuxAuto_FallsBackToNullWhenNoScaleConfigured()
    {
        UiScaleResolution result = UiScaleResolver.Resolve(
            UiScaleSetting.Auto,
            isLinux: true,
            _ => null,
            _ => "[General]\nforceFontDPI=0\n",
            homeDirectory: "/home/tester",
            xdgConfigHome: "/home/tester/.config");

        Assert.Null(result.GlobalScaleFactor);
        Assert.Equal("Default", result.Source);
    }

    [Fact]
    public void FormatScaleFactor_UsesInvariantCultureAndClamps()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal("1.25", UiScaleResolver.FormatScaleFactor(1.25));
            Assert.Equal("1.5", UiScaleResolver.FormatScaleFactor(1.5));
            Assert.Equal("1", UiScaleResolver.FormatScaleFactor(0.5));
            Assert.Equal("2", UiScaleResolver.FormatScaleFactor(3.0));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private sealed class InMemorySettingsStore(AppSettings initial) : IAppSettingsStore
    {
        private AppSettings _settings = initial;
        public AppSettings Load() => _settings;
        public void Save(AppSettings settings) => _settings = settings;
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

    private sealed class StubShellService : IPlatformShellService
    {
        public bool SupportsLaunchOnStartup => false;
        public bool IsLaunchOnStartupEnabled() => false;
        public void SetLaunchOnStartupEnabled(bool enabled) { }
    }

    private sealed class StubPrerequisitesChecker : IAudioPrerequisitesChecker
    {
        public AudioDiagnosticStatus Check() => new("Equalizer APO", true, @"C:\APO", true, true, @"C:\rnnoise.dll", true, @"C:\svv.exe", []);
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
}
