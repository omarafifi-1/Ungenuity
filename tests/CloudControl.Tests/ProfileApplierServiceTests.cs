using CloudControl.App.Services;
using CloudControl.Core.Capabilities;
using CloudControl.Core.Interfaces;
using CloudControl.Core.Models;

namespace CloudControl.Tests;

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
        public List<UserProfile> AppliedProfiles { get; } = [];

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
        public List<SpatialMode> RequestedModes { get; } = [];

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

    private sealed class FakeSidetoneHeadsetDriver(HeadsetCapabilities capabilities, bool isConnected)
        : IHeadsetDriver, ISidetoneControl
    {
        public string DisplayName => "Mock Headset";
        public HeadsetCapabilities Capabilities => capabilities;
        public bool IsConnected { get; private set; } = isConnected;

#pragma warning disable CS0067
        public event EventHandler<bool>? ConnectionChanged;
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
}
