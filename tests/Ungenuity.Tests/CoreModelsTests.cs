using Ungenuity.Core.Capabilities;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests;

public sealed class CoreModelsTests
{
    [Fact]
    public void HeadsetCapabilities_HasDistinctBitFlags()
    {
        var flags = new[]
        {
            HeadsetCapabilities.SidetoneToggle,
            HeadsetCapabilities.SidetoneLevel,
            HeadsetCapabilities.BatteryStatus,
            HeadsetCapabilities.AutoPowerOff,
            HeadsetCapabilities.HardwareEq,
            HeadsetCapabilities.VoicePrompts,
            HeadsetCapabilities.HardwareMicMuteEvents,
            HeadsetCapabilities.Experimental,
            HeadsetCapabilities.BoomMicDetection,
            HeadsetCapabilities.HardwareSidetoneStatus,
            HeadsetCapabilities.HardwareSurroundStatus,
        };

        Assert.Equal(0, (int)HeadsetCapabilities.None);
        Assert.Equal(flags.Length, flags.Distinct().Count());

        foreach (var flag in flags)
        {
            int raw = (int)flag;
            Assert.True(raw > 0 && (raw & (raw - 1)) == 0, $"{flag} must be a single power-of-two bit.");
        }

        var combined = HeadsetCapabilities.SidetoneToggle | HeadsetCapabilities.SidetoneLevel;
        Assert.True(combined.HasFlag(HeadsetCapabilities.SidetoneToggle));
        Assert.True(combined.HasFlag(HeadsetCapabilities.SidetoneLevel));
        Assert.False(combined.HasFlag(HeadsetCapabilities.BatteryStatus));
    }

    [Fact]
    public void EqProfile_CreateFlat_ProducesTenFlatBands()
    {
        var flat = EqProfile.CreateFlat();

        Assert.Equal("Flat", flat.Name);
        Assert.Equal(0.0, flat.PreampDb);
        Assert.Equal(EqProfile.ExpectedBandCount, flat.Bands.Count);
        Assert.All(flat.Bands, band => Assert.Equal(0.0, band.GainDb));
        Assert.Equal(EqProfile.DefaultBandFrequenciesHz, flat.Bands.Select(b => b.FrequencyHz).ToArray());
    }

    [Fact]
    public void DomainRecords_AreImmutableAndSupportWithExpressions()
    {
        var originalBand = new EqBand(1000, 0.0);
        var boostedBand = originalBand with { GainDb = 3.5 };
        Assert.Equal(0.0, originalBand.GainDb);
        Assert.Equal(3.5, boostedBand.GainDb);
        Assert.Equal(1.41, boostedBand.QFactor);

        var originalMic = MicDspSettings.Default;
        var updatedMic = originalMic with
        {
            RnNoiseEnabled = true,
            RnnoiseChunkData = "abc123",
            HighPassEnabled = true,
            HighPassHz = 90.0,
            LowGainDb = -1.5,
            MidGainDb = 2.0,
            HighGainDb = 1.0,
            GainDb = 2.5,
        };
        Assert.False(originalMic.RnNoiseEnabled);
        Assert.Null(originalMic.RnnoiseChunkData);
        Assert.False(originalMic.HighPassEnabled);
        Assert.Equal(90.0, originalMic.HighPassHz);
        Assert.True(updatedMic.RnNoiseEnabled);
        Assert.Equal("abc123", updatedMic.RnnoiseChunkData);
        Assert.Equal(2.5, updatedMic.GainDb);

        var profile = new UserProfile(
            Id: "default",
            Name: "Default",
            EqProfile: EqProfile.CreateFlat(),
            MicDspSettings: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off,
            SidetoneEnabled: true);

        var gamingProfile = profile with
        {
            SpatialMode = SpatialMode.HeSuVi,
            HeSuViWavPath = @"C:\Program Files\EqualizerAPO\config\HeSuVi\hrtf.wav",
            SidetoneLevelPercent = 75,
        };
        Assert.Equal(SpatialMode.Off, profile.SpatialMode);
        Assert.Null(profile.HeSuViWavPath);
        Assert.Null(profile.SidetoneLevelPercent);
        Assert.Equal(SpatialMode.HeSuVi, gamingProfile.SpatialMode);
        Assert.Equal(@"C:\Program Files\EqualizerAPO\config\HeSuVi\hrtf.wav", gamingProfile.HeSuViWavPath);
        Assert.Equal(75, gamingProfile.SidetoneLevelPercent);

        var switchResult = new SpatialSwitchResult(true, SpatialMode.DtsHeadphoneX, "SoundVolumeView.exe", 0);
        Assert.True(switchResult.Succeeded);
        Assert.Equal(SpatialMode.DtsHeadphoneX, switchResult.RequestedMode);

        var diag = new AudioDiagnosticStatus(
            IsEqualizerApoInstalled: true,
            EqualizerApoInstallPath: @"C:\Program Files\EqualizerAPO",
            HasMasterConfigIncludes: true,
            IsRnNoisePluginInstalled: false,
            RnNoisePluginPath: null,
            IsSoundVolumeViewAvailable: true,
            SoundVolumeViewPath: "SoundVolumeView.exe",
            Warnings: ["RNNoise missing"]);
        Assert.True(diag.IsEqualizerApoInstalled);
        Assert.Single(diag.Warnings);

        var volArgs = new AudioVolumeChangedEventArgs("ep-1", IsCapture: true, 0.75f, Muted: false);
        Assert.True(volArgs.IsCapture);
        Assert.Equal(0.75f, volArgs.MasterVolumeScalar);

        var battery = new BatteryStatus(87, IsCharging: true);
        Assert.Equal(87, battery.Percent);
        Assert.True(battery.IsCharging);

        Assert.Equal("HyperX Cloud III", HeadsetAudioTarget.Cloud3Wired.EndpointNameToken);
        Assert.Equal("Headphones HyperX Cloud III", HeadsetAudioTarget.Cloud3Wired.PlaybackApoDeviceScope);
        Assert.Equal("Microphone HyperX Cloud III", HeadsetAudioTarget.Cloud3Wired.CaptureApoDeviceScope);
        Assert.Equal(@"HyperX Cloud III\Device\Headphones\Render", HeadsetAudioTarget.Cloud3Wired.SpatialDeviceId);

        Assert.Equal("HyperX Cloud III Wireless", HeadsetAudioTarget.Cloud3Wireless.EndpointNameToken);
        Assert.Equal("Headphones HyperX Cloud III Wireless", HeadsetAudioTarget.Cloud3Wireless.PlaybackApoDeviceScope);
        Assert.Equal("Microphone HyperX Cloud III Wireless", HeadsetAudioTarget.Cloud3Wireless.CaptureApoDeviceScope);
        Assert.Equal(@"HyperX Cloud III Wireless\Device\Headphones\Render", HeadsetAudioTarget.Cloud3Wireless.SpatialDeviceId);

        Assert.Equal("HyperX Cloud III S Wireless", HeadsetAudioTarget.Cloud3SWireless.EndpointNameToken);
        Assert.Equal("Speakers HyperX Cloud III S Wireless", HeadsetAudioTarget.Cloud3SWireless.PlaybackApoDeviceScope);
        Assert.Equal("Microphone HyperX Cloud III S Wireless", HeadsetAudioTarget.Cloud3SWireless.CaptureApoDeviceScope);
        Assert.Equal(@"HyperX Cloud III S Wireless\Device\Speakers\Render", HeadsetAudioTarget.Cloud3SWireless.SpatialDeviceId);

        Assert.Equal("HyperX Cloud Alpha Wireless", HeadsetAudioTarget.CloudAlphaWireless.EndpointNameToken);
        Assert.Equal("Headphones HyperX Cloud Alpha Wireless", HeadsetAudioTarget.CloudAlphaWireless.PlaybackApoDeviceScope);
        Assert.Equal("Microphone HyperX Cloud Alpha Wireless", HeadsetAudioTarget.CloudAlphaWireless.CaptureApoDeviceScope);
        Assert.Equal(@"HyperX Cloud Alpha Wireless\Device\Headphones\Render", HeadsetAudioTarget.CloudAlphaWireless.SpatialDeviceId);

        Assert.Equal("HyperX Cloud II Wireless", HeadsetAudioTarget.Cloud2WirelessKingston.EndpointNameToken);
        Assert.Equal("Speakers HyperX Cloud II Wireless", HeadsetAudioTarget.Cloud2WirelessKingston.PlaybackApoDeviceScope);
        Assert.Equal("Microphone HyperX Cloud II Wireless", HeadsetAudioTarget.Cloud2WirelessKingston.CaptureApoDeviceScope);
        Assert.Equal(@"HyperX Cloud II Wireless\Device\Speakers\Render", HeadsetAudioTarget.Cloud2WirelessKingston.SpatialDeviceId);

        var mmEndpoint = new AudioEndpointInfo(
            "{0.0.0.00000000}.{2b61f443-350a-4a04-869f-c318b3878296}",
            "Speakers (HyperX Cloud III S Wireless)",
            IsDefault: true,
            DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless");
        Assert.Equal("{2b61f443-350a-4a04-869f-c318b3878296}", mmEndpoint.EndpointGuid);
        Assert.Equal("HyperX Cloud III S Wireless", mmEndpoint.DeviceInterfaceFriendlyName);
        Assert.True(AudioEndpointInfo.IsMmDeviceId(mmEndpoint.Id));

        var legacyEndpoint = new AudioEndpointInfo("pb-1", "Headphones (HyperX Cloud III)", IsDefault: true);
        Assert.Null(legacyEndpoint.EndpointGuid);
        Assert.Null(legacyEndpoint.DeviceInterfaceFriendlyName);
        Assert.False(AudioEndpointInfo.IsMmDeviceId(legacyEndpoint.Id));
        Assert.Null(AudioEndpointInfo.ExtractEndpointGuid(null));
        Assert.Null(AudioEndpointInfo.ExtractEndpointGuid("{0.0.0.00000000}.not-a-guid"));

        Assert.Equal(0, (int)HeadsetConnectionState.Disconnected);
        Assert.Equal(1, (int)HeadsetConnectionState.Standby);
        Assert.Equal(2, (int)HeadsetConnectionState.Connected);
    }

    [Fact]
    public void SpatialMode_ContainsExpectedModes()
    {
        var values = Enum.GetValues<SpatialMode>();

        Assert.Equal(
            [SpatialMode.Off, SpatialMode.DtsHeadphoneX, SpatialMode.WindowsSonic, SpatialMode.HeSuVi],
            values);
    }
}
