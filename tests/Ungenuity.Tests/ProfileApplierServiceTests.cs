using Ungenuity.App.Services;
using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Interfaces;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.Services;

namespace Ungenuity.Tests;

public sealed class ProfileApplierServiceTests
{
    [Fact]
    public async Task ApplyProfileAsync_AppliesDspSpatialAndPerceptualSidetone()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var driver = new FakeSidetoneHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            isConnected: true);
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var profile = new UserProfile(
            Id: "fps",
            Name: "FPS",
            EqProfile: EqProfile.CreateFlat("FPS"),
            MicDspSettings: new MicDspSettings(RnNoiseEnabled: true, HighPassEnabled: true, HighPassHz: 100),
            SpatialMode: SpatialMode.DtsHeadphoneX,
            HeSuViWavPath: null,
            SidetoneEnabled: true,
            SidetoneLevelPercent: 50);

        ProfileApplyResult result = await applier.ApplyProfileAsync(profile, driver, eqBypassed: false);

        Assert.True(result.DspSucceeded);
        Assert.Null(result.DspError);
        Assert.NotNull(result.SpatialResult);
        Assert.True(result.SpatialResult.Succeeded);
        Assert.True(result.HardwareSucceeded);

        var writtenProfile = Assert.Single(dspWriter.AppliedProfiles);
        Assert.Equal("fps", writtenProfile.Id);
        Assert.Equal([SpatialMode.DtsHeadphoneX], spatialService.RequestedModes);
        Assert.Equal([true], driver.SidetoneEnabledWrites);
        Assert.Equal([SidetoneCurveMapper.UiPercentToDriverPercent(50)], driver.SidetoneLevelWrites);
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenEqBypassed_WritesFlatEqWhilePreservingMicAndSpatial()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var boostedEq = new EqProfile(
            "Boosted",
            PreampDb: -2.0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, 6.0)).ToArray());

        var profile = new UserProfile(
            Id: "custom",
            Name: "Custom",
            EqProfile: boostedEq,
            MicDspSettings: new MicDspSettings(RnNoiseEnabled: true),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\hrtf.wav");

        ProfileApplyResult result = await applier.ApplyProfileAsync(profile, driver: null, eqBypassed: true);

        Assert.True(result.DspSucceeded);
        var written = Assert.Single(dspWriter.AppliedProfiles);
        Assert.Equal(0.0, written.EqProfile.PreampDb);
        Assert.All(written.EqProfile.Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.Equal(SpatialMode.HeSuVi, written.SpatialMode);
        Assert.Equal(@"C:\hrtf.wav", written.HeSuViWavPath);
        Assert.True(written.MicDspSettings.RnNoiseEnabled);
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenProfileEqBypassedIsTrueAndOverrideOmitted_FlattensSoftwareAndHardwareEq()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var wirelessDriver = new FakeWirelessHardwareDriver(HeadsetCapabilities.HardwareEq);
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var boostedEq = new EqProfile(
            "Boosted",
            PreampDb: -2.0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, 6.0)).ToArray());

        var profile = new UserProfile(
            Id: "bypassed",
            Name: "Bypassed",
            EqProfile: boostedEq,
            MicDspSettings: new MicDspSettings(RnNoiseEnabled: true),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\hrtf.wav",
            HardwareEqEnabled: true,
            EqBypassed: true);

        ProfileApplyResult result = await applier.ApplyProfileAsync(profile, wirelessDriver);

        Assert.True(result.DspSucceeded);
        Assert.True(result.HardwareSucceeded);

        var written = Assert.Single(dspWriter.AppliedProfiles);
        Assert.True(written.EqBypassed);
        Assert.Equal(0.0, written.EqProfile.PreampDb);
        Assert.All(written.EqProfile.Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.Equal(SpatialMode.HeSuVi, written.SpatialMode);
        Assert.Equal(@"C:\hrtf.wav", written.HeSuViWavPath);
        Assert.True(written.MicDspSettings.RnNoiseEnabled);

        Assert.Equal([true], wirelessDriver.HardwareEqEnabledWrites);
        var hwEq = Assert.Single(wirelessDriver.HardwareEqProfileWrites);
        Assert.Equal(0.0, hwEq.PreampDb);
        Assert.All(hwEq.Bands, b => Assert.Equal(0.0, b.GainDb));
    }

    [Fact]
    public async Task ApplyHardwareStateAsync_SkipsWritesWhenDisconnectedOrCapabilityMissing()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var disconnectedDriver = new FakeSidetoneHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            isConnected: false);
        HardwareApplyResult r1 = await applier.ApplyHardwareStateAsync(disconnectedDriver, true, 75);
        Assert.True(r1.Succeeded);
        Assert.Empty(disconnectedDriver.SidetoneEnabledWrites);
        Assert.Empty(disconnectedDriver.SidetoneLevelWrites);

        var noSidetoneDriver = new FakeSidetoneHeadsetDriver(HeadsetCapabilities.BatteryStatus, isConnected: true);
        HardwareApplyResult r2 = await applier.ApplyHardwareStateAsync(noSidetoneDriver, true, 75);
        Assert.True(r2.Succeeded);
        Assert.Empty(noSidetoneDriver.SidetoneEnabledWrites);
        Assert.Empty(noSidetoneDriver.SidetoneLevelWrites);

        var standbyDriver = new FakeSidetoneHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            isConnected: false,
            connectionState: HeadsetConnectionState.Standby);
        HardwareApplyResult r3 = await applier.ApplyHardwareStateAsync(standbyDriver, true, 75);
        Assert.True(r3.Succeeded);
        Assert.Empty(standbyDriver.SidetoneEnabledWrites);
        Assert.Empty(standbyDriver.SidetoneLevelWrites);
    }

    [Fact]
    public async Task ApplyHardwareStateAsync_AppliesVoicePromptsAndHardwareEqOnlyWhenEnabled()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var target = new HeadsetAudioTarget(
            "HyperX Cloud III Wireless",
            "Headphones HyperX Cloud III Wireless",
            "Microphone HyperX Cloud III Wireless",
            @"HyperX Cloud III Wireless\Device\Headphones\Render");
        applier.SetAudioTarget(target);
        Assert.Equal(target, dspWriter.LastAudioTarget);
        Assert.Equal(target, spatialService.LastAudioTarget);

        var wirelessDriver = new FakeWirelessHardwareDriver(
            HeadsetCapabilities.VoicePrompts | HeadsetCapabilities.HardwareEq | HeadsetCapabilities.AutoPowerOff);

        var eq = EqProfile.CreateFlat("TestEQ");

        // hardwareEqEnabled == false -> SetHardwareEqEnabledAsync(false), NO ApplyHardwareEqAsync
        HardwareApplyResult disabledResult = await applier.ApplyHardwareStateAsync(
            wirelessDriver,
            sidetoneEnabled: null,
            sidetoneUiPercent: null,
            autoPowerOffMinutes: 15,
            voicePromptsEnabled: true,
            hardwareEqEnabled: false,
            hardwareEqProfile: eq);
        Assert.True(disabledResult.Succeeded);
        Assert.Equal([15], wirelessDriver.AutoPowerOffWrites);
        Assert.Equal([true], wirelessDriver.VoicePromptWrites);
        Assert.Equal([false], wirelessDriver.HardwareEqEnabledWrites);
        Assert.Empty(wirelessDriver.HardwareEqProfileWrites);

        // hardwareEqEnabled == null -> NO ApplyHardwareEqAsync
        await applier.ApplyHardwareStateAsync(
            wirelessDriver,
            sidetoneEnabled: null,
            sidetoneUiPercent: null,
            hardwareEqEnabled: null,
            hardwareEqProfile: eq);
        Assert.Empty(wirelessDriver.HardwareEqProfileWrites);

        // hardwareEqEnabled == true -> calls both SetHardwareEqEnabledAsync(true) and ApplyHardwareEqAsync(eq)
        await applier.ApplyHardwareStateAsync(
            wirelessDriver,
            sidetoneEnabled: null,
            sidetoneUiPercent: null,
            hardwareEqEnabled: true,
            hardwareEqProfile: eq);
        Assert.Equal([false, true], wirelessDriver.HardwareEqEnabledWrites);
        Assert.Single(wirelessDriver.HardwareEqProfileWrites);
    }

    [Fact]
    public async Task ApplyHardwareStateAsync_UsesLinearMappingWhenDriverDeclaresSymmetric6DbRange()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var linearDriver = new FakeSidetoneHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            isConnected: true,
            gainRange: SidetoneGainRange.Symmetric6Db);
        var applier = new ProfileApplierService(dspWriter, spatialService);

        HardwareApplyResult result = await applier.ApplyHardwareStateAsync(
            linearDriver,
            sidetoneEnabled: true,
            sidetoneUiPercent: 50);

        Assert.True(result.Succeeded);
        Assert.Equal([true], linearDriver.SidetoneEnabledWrites);
        Assert.Equal([50], linearDriver.SidetoneLevelWrites);
    }

    [Fact]
    public async Task ApplyHardwareStateAsync_UsesLinearMappingWhenDriverDeclaresDiscreteSteps0To5Range()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var discreteDriver = new FakeSidetoneHeadsetDriver(
            HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel,
            isConnected: true,
            gainRange: SidetoneGainRange.DiscreteSteps0To5);
        var applier = new ProfileApplierService(dspWriter, spatialService);

        HardwareApplyResult result = await applier.ApplyHardwareStateAsync(
            discreteDriver,
            sidetoneEnabled: true,
            sidetoneUiPercent: 60);

        Assert.True(result.Succeeded);
        Assert.Equal([true], discreteDriver.SidetoneEnabledWrites);
        Assert.Equal([60], discreteDriver.SidetoneLevelWrites);
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenHardwareEqEnabledAndConnected_FlattensSoftwarePlaybackEqAndPreservesSpatialAndMic()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);
        var wirelessDriver = new FakeWirelessHardwareDriver(
            HeadsetCapabilities.HardwareEq | HeadsetCapabilities.VoicePrompts);

        var boostedEq = new EqProfile(
            "Bass",
            PreampDb: -3.0,
            Bands: EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, 5.0)).ToArray());

        var profile = new UserProfile(
            Id: "bass",
            Name: "Bass",
            EqProfile: boostedEq,
            MicDspSettings: new MicDspSettings(RnNoiseEnabled: true),
            SpatialMode: SpatialMode.HeSuVi,
            HeSuViWavPath: @"C:\hrtf.wav",
            HardwareEqEnabled: true);

        ProfileApplyResult result = await applier.ApplyProfileAsync(profile, wirelessDriver, eqBypassed: false);

        Assert.True(result.DspSucceeded);
        Assert.True(result.HardwareSucceeded);

        // Equalizer APO receives flat software EQ while Spatial & Mic remain intact
        var dspProfile = Assert.Single(dspWriter.AppliedProfiles);
        Assert.Equal(0.0, dspProfile.EqProfile.PreampDb);
        Assert.All(dspProfile.EqProfile.Bands, b => Assert.Equal(0.0, b.GainDb));
        Assert.Equal(SpatialMode.HeSuVi, dspProfile.SpatialMode);
        Assert.Equal(@"C:\hrtf.wav", dspProfile.HeSuViWavPath);
        Assert.True(dspProfile.MicDspSettings.RnNoiseEnabled);

        // Hardware receives the real boosted EQ curve
        var hwEq = Assert.Single(wirelessDriver.HardwareEqProfileWrites);
        Assert.All(hwEq.Bands, b => Assert.Equal(5.0, b.GainDb));
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenHardwareEqIsNull_MakesZeroHardwareEqCalls()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);
        var wirelessDriver = new FakeWirelessHardwareDriver(HeadsetCapabilities.HardwareEq);

        var profile = new UserProfile(
            Id: "flat",
            Name: "Flat",
            EqProfile: new EqProfile("Flat", 0.0, EqProfile.DefaultBandFrequenciesHz.Select(f => new EqBand(f, 3.0)).ToArray()),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off,
            HardwareEqEnabled: null);

        await applier.ApplyProfileAsync(profile, wirelessDriver, eqBypassed: false);

        Assert.Empty(wirelessDriver.HardwareEqEnabledWrites);
        Assert.Empty(wirelessDriver.HardwareEqProfileWrites);
        var dspProfile = Assert.Single(dspWriter.AppliedProfiles);
        Assert.All(dspProfile.EqProfile.Bands, b => Assert.Equal(3.0, b.GainDb));
    }

    [Fact]
    public void SetResolvedEndpoints_ForwardsToDspWriterAndSpatialService()
    {
        var dspWriter = new FakeDspConfigWriter();
        var spatialService = new FakeSpatialAudioService();
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var playback = new AudioEndpointInfo(
            "{0.0.0.00000000}.{2b61f443-350a-4a04-869f-c318b3878296}",
            "Speakers (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");
        var capture = new AudioEndpointInfo(
            "{0.0.1.00000000}.{9a11c222-1111-4444-8888-aabbccddeeff}",
            "Microphone (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");

        applier.SetResolvedEndpoints(playback, capture);

        Assert.Equal(playback, dspWriter.LastResolvedPlayback);
        Assert.Equal(capture, dspWriter.LastResolvedCapture);
        Assert.Equal(playback, spatialService.LastResolvedPlayback);
    }

    [Fact]
    public async Task ApplyProfileAsync_HandlesDspPermissionErrorAndFailedSpatialGracefully()
    {
        var dspWriter = new FakeDspConfigWriter { ThrowOnWrite = new UnauthorizedAccessException("Access denied") };
        var spatialService = new FakeSpatialAudioService
        {
            NextResult = new SpatialSwitchResult(
                Succeeded: false,
                RequestedMode: SpatialMode.DtsHeadphoneX,
                ErrorMessage: "SoundVolumeView.exe missing"),
        };
        var applier = new ProfileApplierService(dspWriter, spatialService);

        var profile = new UserProfile(
            Id: "flat",
            Name: "Flat",
            EqProfile: EqProfile.CreateFlat(),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.DtsHeadphoneX);

        ProfileApplyResult result = await applier.ApplyProfileAsync(profile, driver: null);

        Assert.False(result.DspSucceeded);
        Assert.Equal("Access denied", result.DspError);
        Assert.NotNull(result.SpatialResult);
        Assert.False(result.SpatialResult.Succeeded);
        Assert.Equal("SoundVolumeView.exe missing", result.SpatialResult.ErrorMessage);
    }

    private sealed class FakeDspConfigWriter : IDspConfigWriter
    {
        public Exception? ThrowOnWrite { get; set; }
        public HeadsetAudioTarget? LastAudioTarget { get; private set; }
        public AudioEndpointInfo? LastResolvedPlayback { get; private set; }
        public AudioEndpointInfo? LastResolvedCapture { get; private set; }
        public List<UserProfile> AppliedProfiles { get; } = [];

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) => LastAudioTarget = audioTarget;

        public void SetResolvedEndpoints(AudioEndpointInfo? playbackEndpoint, AudioEndpointInfo? captureEndpoint)
        {
            LastResolvedPlayback = playbackEndpoint;
            LastResolvedCapture = captureEndpoint;
        }

        public void EnsureMasterConfigIncludes()
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }
        }

        public Task ApplyEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default) =>
            ApplyPlaybackAsync(eqProfile, SpatialMode.Off, null, cancellationToken);

        public Task ApplyPlaybackAsync(
            EqProfile eqProfile,
            SpatialMode spatialMode = SpatialMode.Off,
            string? heSuViWavPath = null,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            return Task.CompletedTask;
        }

        public Task ApplyMicDspAsync(MicDspSettings micSettings, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            return Task.CompletedTask;
        }

        public Task ApplyProfileAsync(UserProfile profile, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            AppliedProfiles.Add(profile);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSpatialAudioService : ISpatialAudioService
    {
        public SpatialSwitchResult? NextResult { get; set; }
        public HeadsetAudioTarget? LastAudioTarget { get; private set; }
        public AudioEndpointInfo? LastResolvedPlayback { get; private set; }
        public List<SpatialMode> RequestedModes { get; } = [];

        public void SetAudioTarget(HeadsetAudioTarget audioTarget) => LastAudioTarget = audioTarget;

        public void SetResolvedPlaybackEndpoint(AudioEndpointInfo? playbackEndpoint) => LastResolvedPlayback = playbackEndpoint;

        public Task<SpatialMode> GetActiveModeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(RequestedModes.LastOrDefault());

        public Task<SpatialSwitchResult> SetModeAsync(SpatialMode mode, CancellationToken cancellationToken = default)
        {
            RequestedModes.Add(mode);
            return Task.FromResult(
                NextResult ?? new SpatialSwitchResult(Succeeded: true, RequestedMode: mode, ExitCode: 0));
        }

        public Task<IReadOnlyList<SpatialMode>> GetAvailableModesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SpatialMode>>(
                [SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi]);
    }

    private sealed class FakeSidetoneHeadsetDriver(
        HeadsetCapabilities capabilities,
        bool isConnected,
        HeadsetConnectionState? connectionState = null,
        SidetoneGainRange? gainRange = null)
        : IHeadsetDriver, ISidetoneControl
    {
        public string DisplayName => "Mock Headset";
        public HeadsetCapabilities Capabilities => capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public SidetoneGainRange SidetoneGainRange => gainRange ?? SidetoneGainRange.Cloud3WiredDefault;
        public HeadsetConnectionState ConnectionState =>
            connectionState ?? (IsConnected ? HeadsetConnectionState.Connected : HeadsetConnectionState.Disconnected);
        public bool IsConnected { get; private set; } = isConnected;

#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067

        public List<bool> SidetoneEnabledWrites { get; } = [];
        public List<int> SidetoneLevelWrites { get; } = [];

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<bool> GetSidetoneEnabledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(SidetoneEnabledWrites.LastOrDefault());

        public Task SetSidetoneEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            SidetoneEnabledWrites.Add(enabled);
            return Task.CompletedTask;
        }

        public Task<int> GetSidetoneLevelAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(SidetoneLevelWrites.LastOrDefault());

        public Task SetSidetoneLevelAsync(int level, CancellationToken cancellationToken = default)
        {
            SidetoneLevelWrites.Add(level);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeWirelessHardwareDriver(HeadsetCapabilities capabilities)
        : IHeadsetDriver, IAutoPowerOffControl, IVoicePromptControl, IHardwareEqControl
    {
        public string DisplayName => "Fake Wireless";
        public HeadsetCapabilities Capabilities => capabilities;
        public HeadsetAudioTarget AudioTarget => HeadsetAudioTarget.Cloud3Wired;
        public HeadsetConnectionState ConnectionState => HeadsetConnectionState.Connected;
        public bool IsConnected => true;

#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
        public event EventHandler<HeadsetConnectionState>? ConnectionStateChanged;
#pragma warning restore CS0067

        public List<int> AutoPowerOffWrites { get; } = [];
        public List<bool> VoicePromptWrites { get; } = [];
        public List<bool> HardwareEqEnabledWrites { get; } = [];
        public List<EqProfile> HardwareEqProfileWrites { get; } = [];

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> GetAutoPowerOffMinutesAsync(CancellationToken cancellationToken = default) => Task.FromResult(20);
        public Task SetAutoPowerOffMinutesAsync(int minutes, CancellationToken cancellationToken = default)
        {
            AutoPowerOffWrites.Add(minutes);
            return Task.CompletedTask;
        }
        public Task<bool> GetVoicePromptsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task SetVoicePromptsEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            VoicePromptWrites.Add(enabled);
            return Task.CompletedTask;
        }
        public Task<bool?> GetHardwareEqEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult<bool?>(false);
        public Task SetHardwareEqEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            HardwareEqEnabledWrites.Add(enabled);
            return Task.CompletedTask;
        }
        public Task ApplyHardwareEqAsync(EqProfile eqProfile, CancellationToken cancellationToken = default)
        {
            HardwareEqProfileWrites.Add(eqProfile);
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
