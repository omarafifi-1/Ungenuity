namespace Ungenuity.Core.Models;

public sealed record UserProfile(
    string Id,
    string Name,
    EqProfile EqProfile,
    MicDspSettings MicDspSettings,
    SpatialMode SpatialMode,
    string? HeSuViWavPath = null,
    bool? SidetoneEnabled = null,
    int? SidetoneLevelPercent = null,
    int? AutoPowerOffMinutes = null,
    bool? VoicePromptsEnabled = null,
    bool? HardwareEqEnabled = null,
    bool EqBypassed = false);
