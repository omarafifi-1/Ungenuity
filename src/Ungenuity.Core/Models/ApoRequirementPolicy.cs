using Ungenuity.Core.Capabilities;

namespace Ungenuity.Core.Models;

/// <summary>
/// Pure policy helper determining whether Equalizer APO is required for a given profile and driver capability set.
/// </summary>
public static class ApoRequirementPolicy
{
    public const double ZeroEpsilon = 1e-6;

    public static bool HasNonFlatEq(EqProfile eqProfile)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        if (Math.Abs(eqProfile.PreampDb) >= ZeroEpsilon)
        {
            return true;
        }

        foreach (EqBand band in eqProfile.Bands)
        {
            if (Math.Abs(band.GainDb) >= ZeroEpsilon)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSoftwareEqRequired(
        EqProfile eqProfile,
        bool eqBypassed,
        bool hardwareEqEnabled,
        HeadsetCapabilities driverCapabilities)
    {
        ArgumentNullException.ThrowIfNull(eqProfile);

        if (eqBypassed)
        {
            return false;
        }

        if (hardwareEqEnabled && driverCapabilities.HasFlag(HeadsetCapabilities.HardwareEq))
        {
            return false;
        }

        return HasNonFlatEq(eqProfile);
    }

    public static bool IsMicDspRequired(MicDspSettings micSettings)
    {
        ArgumentNullException.ThrowIfNull(micSettings);

        return micSettings.RnNoiseEnabled ||
               micSettings.HighPassEnabled ||
               Math.Abs(micSettings.LowGainDb) >= ZeroEpsilon ||
               Math.Abs(micSettings.MidGainDb) >= ZeroEpsilon ||
               Math.Abs(micSettings.HighGainDb) >= ZeroEpsilon ||
               Math.Abs(micSettings.GainDb) >= ZeroEpsilon;
    }

    public static bool IsHeSuViRequired(SpatialMode spatialMode) =>
        spatialMode == SpatialMode.HeSuVi;

    public static bool IsPlaybackApoRequired(
        EqProfile eqProfile,
        SpatialMode spatialMode,
        bool eqBypassed,
        bool hardwareEqEnabled,
        HeadsetCapabilities driverCapabilities) =>
        IsSoftwareEqRequired(eqProfile, eqBypassed, hardwareEqEnabled, driverCapabilities) ||
        IsHeSuViRequired(spatialMode);

    public static bool IsApoRequired(
        UserProfile profile,
        HeadsetCapabilities driverCapabilities,
        bool? eqBypassedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        bool effectiveEqBypassed = eqBypassedOverride ?? profile.EqBypassed;
        bool hardwareEqEnabled = profile.HardwareEqEnabled == true;

        return IsSoftwareEqRequired(profile.EqProfile, effectiveEqBypassed, hardwareEqEnabled, driverCapabilities) ||
               IsMicDspRequired(profile.MicDspSettings) ||
               IsHeSuViRequired(profile.SpatialMode);
    }

    public static string? DescribeRequiredApoFeature(
        UserProfile profile,
        HeadsetCapabilities driverCapabilities,
        bool? eqBypassedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        bool effectiveEqBypassed = eqBypassedOverride ?? profile.EqBypassed;
        bool hardwareEqEnabled = profile.HardwareEqEnabled == true;

        var features = new List<string>(3);
        if (IsSoftwareEqRequired(profile.EqProfile, effectiveEqBypassed, hardwareEqEnabled, driverCapabilities))
        {
            features.Add("Software EQ");
        }

        if (IsMicDspRequired(profile.MicDspSettings))
        {
            features.Add("Microphone DSP");
        }

        if (IsHeSuViRequired(profile.SpatialMode))
        {
            features.Add("HeSuVi spatial audio");
        }

        return features.Count switch
        {
            0 => null,
            1 => features[0],
            2 => $"{features[0]} and {features[1]}",
            _ => $"{features[0]}, {features[1]}, and {features[2]}",
        };
    }
}
