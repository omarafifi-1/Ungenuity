using CloudControl.Core.Capabilities;
using CloudControl.Core.Models;

namespace CloudControl.Tests;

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
        var updatedMic = originalMic with { RnNoiseEnabled = true, GainDb = 2.0 };
        Assert.False(originalMic.RnNoiseEnabled);
        Assert.True(updatedMic.RnNoiseEnabled);
        Assert.Equal(2.0, updatedMic.GainDb);

        var profile = new UserProfile(
            Id: "default",
            Name: "Default",
            Eq: EqProfile.CreateFlat(),
            MicDsp: MicDspSettings.Default,
            SpatialMode: SpatialMode.Off,
            SidetoneEnabled: true);

        var gamingProfile = profile with { SpatialMode = SpatialMode.HeSuVi, SidetoneLevel = 75 };
        Assert.Equal(SpatialMode.Off, profile.SpatialMode);
        Assert.Null(profile.SidetoneLevel);
        Assert.Equal(SpatialMode.HeSuVi, gamingProfile.SpatialMode);
        Assert.Equal(75, gamingProfile.SidetoneLevel);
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
