using System.Globalization;
using Ungenuity.Audio.Windows.Diagnostics;
using Ungenuity.Audio.Windows.Dsp;
using Ungenuity.Audio.Windows.Spatial;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests;

public sealed class EqualizerApoConfigWriterTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "UngenuityTests",
        $"ApoWriter_{Guid.NewGuid():N}");

    public EqualizerApoConfigWriterTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyPlaybackAsync_WritesExactInvariantConfigWithAutoHeadroomAndNoTmpFiles()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        var eqProfile = new EqProfile(
            Name: "FPS",
            PreampDb: -1.5,
            Bands:
            [
                new EqBand(16000, 1.25),
                new EqBand(32, -3.5),
                new EqBand(64, -2.0),
                new EqBand(125, -1.0),
                new EqBand(250, 0.0),
                new EqBand(500, 0.5),
                new EqBand(1000, 1.5),
                new EqBand(2000, 2.75),
                new EqBand(4000, 4.5),
                new EqBand(8000, 3.0),
            ]);

        string heSuViWav = @"C:\Program Files\EqualizerAPO\config\HeSuVi\hrtf.wav";

        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            // Verify decimal formatting remains invariant '.' even under comma-decimal locales.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            await writer.ApplyPlaybackAsync(eqProfile, SpatialMode.HeSuVi, heSuViWav);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        string expected = string.Join("\r\n",
            "Device: Headphones HyperX Cloud III",
            "Preamp: -6 dB",
            "GraphicEQ: 32 -3.5; 64 -2; 125 -1; 250 0; 500 0.5; 1000 1.5; 2000 2.75; 4000 4.5; 8000 3; 16000 1.25",
            $"Convolution: \"{heSuViWav}\"",
            "Device: all",
            string.Empty);

        byte[] rawBytes = await File.ReadAllBytesAsync(writer.PlaybackConfigPath);
        // Must be UTF-8 without BOM so Equalizer APO parses line 1 cleanly.
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        string actual = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        Assert.Equal(expected, actual);
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ApplyPlaybackAsync_WithNegativeBandsAndNonHeSuVi_DoesNotAddExtraHeadroomOrConvolution()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        var eqProfile = new EqProfile(
            Name: "CutOnly",
            PreampDb: 0.0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, -2.5)).ToArray());

        await writer.ApplyPlaybackAsync(
            eqProfile,
            SpatialMode.DtsHeadphoneX,
            @"C:\ignored\when\not\hesuvi.wav");

        string content = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        Assert.Contains("Preamp: 0 dB\r\n", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Convolution:", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyMicDspAsync_AutoDetectsRnNoiseWithoutFakeChunkDataAndEnforcesStrictOrder()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.VstPluginsDirectory);

        string stereoDll = Path.Combine(writer.VstPluginsDirectory, "rnnoise_stereo.dll");
        string monoDll = Path.Combine(writer.VstPluginsDirectory, "rnnoise_mono.dll");
        await File.WriteAllBytesAsync(stereoDll, [0x01]);
        await File.WriteAllBytesAsync(monoDll, [0x02]);

        var micSettings = new MicDspSettings(
            RnNoiseEnabled: true,
            RnnoiseChunkData: null,
            HighPassEnabled: true,
            HighPassHz: 90.0,
            LowGainDb: -1.5,
            MidGainDb: 0.0,
            HighGainDb: 2.25,
            GainDb: 3.5);

        await writer.ApplyMicDspAsync(micSettings);

        string expected = string.Join("\r\n",
            "Device: Microphone HyperX Cloud III",
            $"VSTPlugin: Library \"{monoDll}\"",
            "Filter: ON HP Fc 90 Hz",
            "Filter: ON PK Fc 120 Hz Gain -1.5 dB Q 1",
            "Filter: ON PK Fc 6000 Hz Gain 2.25 dB Q 1",
            "Preamp: 3.5 dB",
            "Device: all",
            string.Empty);

        string actual = await File.ReadAllTextAsync(writer.MicConfigPath);
        Assert.Equal(expected, actual);
        Assert.DoesNotContain("ChunkData", actual, StringComparison.Ordinal);
        Assert.DoesNotContain("Fc 1000 Hz", actual, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ApplyMicDspAsync_EmitsChunkDataOnlyWhenProvidedAndRespectsDllPriority()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.VstPluginsDirectory);

        string libDll = Path.Combine(writer.VstPluginsDirectory, "librnnoise_vst.dll");
        await File.WriteAllBytesAsync(libDll, [0x03]);

        var withChunk = new MicDspSettings(
            RnNoiseEnabled: true,
            RnnoiseChunkData: "001122AABB",
            HighPassEnabled: false,
            HighPassHz: 90.0,
            LowGainDb: 0.0,
            MidGainDb: 1.5,
            HighGainDb: 0.0,
            GainDb: 0.0);

        await writer.ApplyMicDspAsync(withChunk);

        string expected = string.Join("\r\n",
            "Device: Microphone HyperX Cloud III",
            $"VSTPlugin: Library \"{libDll}\" ChunkData \"001122AABB\"",
            "Filter: ON PK Fc 1000 Hz Gain 1.5 dB Q 1",
            "Device: all",
            string.Empty);

        Assert.Equal(expected, await File.ReadAllTextAsync(writer.MicConfigPath));

        string stereoDll = Path.Combine(writer.VstPluginsDirectory, "rnnoise_stereo.dll");
        await File.WriteAllBytesAsync(stereoDll, [0x04]);
        Assert.Equal(stereoDll, writer.ResolveRnNoisePluginPath());
    }

    [Fact]
    public async Task EnsureMasterConfigIncludes_IsNonDestructiveAndIdempotent()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.ConfigDirectory);

        string initialMaster = string.Join("\r\n",
            "# User custom Equalizer APO config",
            "Preamp: -2 dB",
            "# Include: ungenuity_playback.txt",
            "Include: my_other_device.txt",
            string.Empty);

        await File.WriteAllTextAsync(writer.MasterConfigPath, initialMaster);

        writer.EnsureMasterConfigIncludes();

        string afterFirstRun = await File.ReadAllTextAsync(writer.MasterConfigPath);
        string expectedAfterFirstRun = string.Join("\r\n",
            "# User custom Equalizer APO config",
            "Preamp: -2 dB",
            "# Include: ungenuity_playback.txt",
            "Include: my_other_device.txt",
            "Include: ungenuity_playback.txt",
            "Include: ungenuity_mic.txt",
            string.Empty);

        Assert.Equal(expectedAfterFirstRun, afterFirstRun);
        Assert.True(writer.HasMasterConfigIncludes());
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));

        // Second call must leave existing content intact without duplicating lines.
        writer.EnsureMasterConfigIncludes();
        Assert.Equal(expectedAfterFirstRun, await File.ReadAllTextAsync(writer.MasterConfigPath));
    }

    [Fact]
    public async Task EnsureMasterConfigIncludes_RemovesLegacyCloudControlIncludesAndOrphanedFiles()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.ConfigDirectory);

        string legacyPlaybackPath = Path.Combine(writer.ConfigDirectory, EqualizerApoConfigWriter.LegacyPlaybackConfigFileName);
        string legacyMicPath = Path.Combine(writer.ConfigDirectory, EqualizerApoConfigWriter.LegacyMicConfigFileName);
        await File.WriteAllTextAsync(legacyPlaybackPath, "Device: Headphones HyperX Cloud III\r\n");
        await File.WriteAllTextAsync(legacyMicPath, "Device: Microphone HyperX Cloud III\r\n");

        string initialMaster = string.Join("\r\n",
            "# User custom Equalizer APO config",
            "Include: cloudcontrol_playback.txt",
            "Include: \"cloudcontrol_mic.txt\"",
            "# Include: cloudcontrol_playback.txt",
            "Include: my_other_device.txt",
            string.Empty);

        await File.WriteAllTextAsync(writer.MasterConfigPath, initialMaster);

        Assert.False(writer.HasMasterConfigIncludes());

        writer.EnsureMasterConfigIncludes();

        string afterMigration = await File.ReadAllTextAsync(writer.MasterConfigPath);
        string expectedAfterMigration = string.Join("\r\n",
            "# User custom Equalizer APO config",
            "# Include: cloudcontrol_playback.txt",
            "Include: my_other_device.txt",
            "Include: ungenuity_playback.txt",
            "Include: ungenuity_mic.txt",
            string.Empty);

        Assert.Equal(expectedAfterMigration, afterMigration);
        Assert.True(writer.HasMasterConfigIncludes());
        Assert.False(File.Exists(legacyPlaybackPath));
        Assert.False(File.Exists(legacyMicPath));
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));

        // Second call remains idempotent.
        writer.EnsureMasterConfigIncludes();
        Assert.Equal(expectedAfterMigration, await File.ReadAllTextAsync(writer.MasterConfigPath));
    }

    [Fact]
    public void Constructor_RejectsBareHyperXCloudIIIScope()
    {
        Assert.Throws<ArgumentException>(() =>
            new EqualizerApoConfigWriter(_tempRoot, playbackDeviceScope: "HyperX Cloud III"));

        Assert.Throws<ArgumentException>(() =>
            new EqualizerApoConfigWriter(_tempRoot, captureDeviceScope: "HyperX Cloud III"));
    }

    [Fact]
    public void ResolveEqualizerApoRoot_PrefersRegistryAndFallsBackToProgramFiles()
    {
        string customApoPath = Path.Combine(_tempRoot, "CustomAPO");
        string programFilesDir = Path.Combine(_tempRoot, "ProgramFiles");

        Assert.Equal(
            Path.GetFullPath(customApoPath),
            EqualizerApoConfigWriter.ResolveEqualizerApoRoot(() => customApoPath, programFilesDir));

        Assert.Equal(
            Path.GetFullPath(Path.Combine(programFilesDir, "EqualizerAPO")),
            EqualizerApoConfigWriter.ResolveEqualizerApoRoot(() => null, programFilesDir));
    }

    [Fact]
    public void AudioPrerequisitesChecker_ReportsMissingAndAvailablePrerequisites()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        var spatial = new SpatialAudioService(
            appBaseDirectory: Path.Combine(_tempRoot, "app"),
            localAppDataDirectory: Path.Combine(_tempRoot, "local"),
            pathEnvironmentVariable: string.Empty);

        var checker = new AudioPrerequisitesChecker(writer, spatial);
        AudioDiagnosticStatus missingStatus = checker.Check();

        Assert.False(missingStatus.IsEqualizerApoInstalled);
        Assert.False(missingStatus.HasMasterConfigIncludes);
        Assert.False(missingStatus.IsRnNoisePluginInstalled);
        Assert.False(missingStatus.IsSoundVolumeViewAvailable);
        Assert.Equal(4, missingStatus.Warnings.Count);

        Directory.CreateDirectory(writer.ConfigDirectory);
        Directory.CreateDirectory(writer.VstPluginsDirectory);
        File.WriteAllBytes(Path.Combine(writer.VstPluginsDirectory, "rnnoise_mono.dll"), [0x01]);
        writer.EnsureMasterConfigIncludes();

        string toolsDir = Path.Combine(_tempRoot, "app", "Tools");
        Directory.CreateDirectory(toolsDir);
        string svvExe = Path.Combine(toolsDir, "SoundVolumeView.exe");
        File.WriteAllBytes(svvExe, [0x01]);

        AudioDiagnosticStatus readyStatus = checker.Check();
        Assert.True(readyStatus.IsEqualizerApoInstalled);
        Assert.True(readyStatus.HasMasterConfigIncludes);
        Assert.True(readyStatus.IsRnNoisePluginInstalled);
        Assert.True(readyStatus.IsSoundVolumeViewAvailable);
        Assert.Equal(svvExe, readyStatus.SoundVolumeViewPath);
        Assert.Empty(readyStatus.Warnings);
    }

    [Fact]
    public async Task ApplyProfileAsync_EnsuresIncludesAndWritesPlaybackAndMicConfigs()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.VstPluginsDirectory);
        string dll = Path.Combine(writer.VstPluginsDirectory, "rnnoise_mono.dll");
        await File.WriteAllBytesAsync(dll, [0x01]);

        var profile = new UserProfile(
            Id: "fps",
            Name: "FPS",
            EqProfile: EqProfile.CreateFlat("FPS"),
            MicDspSettings: new MicDspSettings(
                RnNoiseEnabled: true,
                HighPassEnabled: true,
                HighPassHz: 90.0,
                MidGainDb: 1.5),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\EqualizerAPO\config\HeSuVi\hesuvi.wav");

        await writer.ApplyProfileAsync(profile);

        Assert.True(writer.HasMasterConfigIncludes());
        Assert.True(File.Exists(writer.PlaybackConfigPath));
        Assert.True(File.Exists(writer.MicConfigPath));

        string playback = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        string mic = await File.ReadAllTextAsync(writer.MicConfigPath);

        Assert.Contains(@"Convolution: ""C:\EqualizerAPO\config\HeSuVi\hesuvi.wav""", playback, StringComparison.Ordinal);
        Assert.Contains($"VSTPlugin: Library \"{dll}\"", mic, StringComparison.Ordinal);
        Assert.Contains("Filter: ON HP Fc 90 Hz", mic, StringComparison.Ordinal);
        Assert.Contains("Filter: ON PK Fc 1000 Hz Gain 1.5 dB Q 1", mic, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenEqBypassed_WritesFlatEqWhilePreservingConvolutionAndMic()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.VstPluginsDirectory);
        string dll = Path.Combine(writer.VstPluginsDirectory, "rnnoise_mono.dll");
        await File.WriteAllBytesAsync(dll, [0x01]);

        var boostedEq = new EqProfile(
            "Boosted",
            PreampDb: -2.0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, 5.5)).ToArray());

        var profile = new UserProfile(
            Id: "bypassed",
            Name: "Bypassed",
            EqProfile: boostedEq,
            MicDspSettings: new MicDspSettings(
                RnNoiseEnabled: true,
                HighPassEnabled: true,
                HighPassHz: 90.0),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\EqualizerAPO\config\HeSuVi\hesuvi.wav",
            EqBypassed: true);

        await writer.ApplyProfileAsync(profile);

        string playback = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        string mic = await File.ReadAllTextAsync(writer.MicConfigPath);

        string expectedFlatBands = string.Join("; ", EqProfile.DefaultBandFrequenciesHz.Select(f => $"{EqualizerApoConfigWriter.FormatInvariant(f)} 0"));
        Assert.Contains("Preamp: 0 dB\r\n", playback, StringComparison.Ordinal);
        Assert.Contains($"GraphicEQ: {expectedFlatBands}\r\n", playback, StringComparison.Ordinal);
        Assert.Contains(@"Convolution: ""C:\EqualizerAPO\config\HeSuVi\hesuvi.wav""", playback, StringComparison.Ordinal);
        Assert.Contains($"VSTPlugin: Library \"{dll}\"", mic, StringComparison.Ordinal);
        Assert.Contains("Filter: ON HP Fc 90 Hz", mic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetAudioTarget_UpdatesPlaybackAndCaptureApoScopesAndRejectsBareWirelessDeviceName()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        var wirelessTarget = new HeadsetAudioTarget(
            EndpointNameToken: "HyperX Cloud III Wireless",
            PlaybackApoDeviceScope: "Headphones HyperX Cloud III Wireless",
            CaptureApoDeviceScope: "Microphone HyperX Cloud III Wireless",
            SpatialDeviceId: @"HyperX Cloud III Wireless\Device\Headphones\Render");

        writer.SetAudioTarget(wirelessTarget);

        await writer.ApplyPlaybackAsync(EqProfile.CreateFlat("Wireless"), SpatialMode.Off);
        await writer.ApplyMicDspAsync(MicDspSettings.Default);

        string playback = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        string mic = await File.ReadAllTextAsync(writer.MicConfigPath);

        Assert.StartsWith("Device: Headphones HyperX Cloud III Wireless\r\n", playback, StringComparison.Ordinal);
        Assert.StartsWith("Device: Microphone HyperX Cloud III Wireless\r\n", mic, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => writer.SetAudioTarget(
            wirelessTarget with { PlaybackApoDeviceScope = "HyperX Cloud III Wireless" }));
        Assert.Throws<ArgumentException>(() => writer.SetAudioTarget(
            wirelessTarget with { CaptureApoDeviceScope = "HyperX Cloud III Wireless" }));
    }

    [Fact]
    public async Task SetResolvedEndpoints_UsesEndpointGuidsAndFallsBackToStaticScopesWhenClearedOrMissing()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        writer.SetAudioTarget(HeadsetAudioTarget.Cloud3SWireless);

        // Without live endpoints, falls back to static Speakers / Microphone scopes.
        await writer.ApplyPlaybackAsync(EqProfile.CreateFlat("Fallback"), SpatialMode.Off);
        await writer.ApplyMicDspAsync(MicDspSettings.Default);
        Assert.StartsWith("Device: Speakers HyperX Cloud III S Wireless\r\n", await File.ReadAllTextAsync(writer.PlaybackConfigPath), StringComparison.Ordinal);
        Assert.StartsWith("Device: Microphone HyperX Cloud III S Wireless\r\n", await File.ReadAllTextAsync(writer.MicConfigPath), StringComparison.Ordinal);

        // With live MMDevice IDs, writes Device: {ENDPOINT_GUID}.
        var playback = new AudioEndpointInfo(
            "{0.0.0.00000000}.{2b61f443-350a-4a04-869f-c318b3878296}",
            "Lautsprecher (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");
        var capture = new AudioEndpointInfo(
            "{0.0.1.00000000}.{9a11c222-1111-4444-8888-aabbccddeeff}",
            "Mikrofon (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");

        writer.SetResolvedEndpoints(playback, capture);
        await writer.ApplyPlaybackAsync(EqProfile.CreateFlat("Guid"), SpatialMode.Off);
        await writer.ApplyMicDspAsync(MicDspSettings.Default);

        Assert.StartsWith("Device: {2b61f443-350a-4a04-869f-c318b3878296}\r\n", await File.ReadAllTextAsync(writer.PlaybackConfigPath), StringComparison.Ordinal);
        Assert.StartsWith("Device: {9a11c222-1111-4444-8888-aabbccddeeff}\r\n", await File.ReadAllTextAsync(writer.MicConfigPath), StringComparison.Ordinal);

        // Switching AudioTarget clears stale resolved GUIDs.
        writer.SetAudioTarget(HeadsetAudioTarget.Cloud3Wired);
        Assert.Equal("Headphones HyperX Cloud III", writer.PlaybackDeviceScope);
        Assert.Equal("Microphone HyperX Cloud III", writer.CaptureDeviceScope);

        // Non-GUID endpoint ID falls back safely to static scope.
        writer.SetResolvedEndpoints(
            new AudioEndpointInfo("pb-1", "Headphones (HyperX Cloud III)", IsDefault: true),
            null);
        Assert.Equal("Headphones HyperX Cloud III", writer.PlaybackDeviceScope);
    }

    [Fact]
    public async Task ApplyPlaybackAsync_WhenPlaybackConfigIsReadOnly_ClearsReadOnlyAndSucceeds()
    {
        var writer = new EqualizerApoConfigWriter(_tempRoot);
        Directory.CreateDirectory(writer.ConfigDirectory);
        await File.WriteAllTextAsync(writer.PlaybackConfigPath, "stale");
        File.SetAttributes(writer.PlaybackConfigPath, File.GetAttributes(writer.PlaybackConfigPath) | FileAttributes.ReadOnly);

        await writer.ApplyPlaybackAsync(EqProfile.CreateFlat("Flat"), SpatialMode.Off);

        string actual = await File.ReadAllTextAsync(writer.PlaybackConfigPath);
        Assert.StartsWith("Device: Headphones HyperX Cloud III\r\n", actual, StringComparison.Ordinal);
        Assert.Equal((FileAttributes)0, File.GetAttributes(writer.PlaybackConfigPath) & FileAttributes.ReadOnly);
        Assert.Empty(Directory.GetFiles(writer.ConfigDirectory, "*.tmp"));
    }
}
