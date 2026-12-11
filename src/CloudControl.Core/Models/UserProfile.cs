namespace CloudControl.Core.Models;

public sealed record UserProfile(
    string Id,
    string Name,
    EqProfile Eq,
    MicDspSettings MicDsp,
    SpatialMode SpatialMode,
    bool? SidetoneEnabled = null,
    int? SidetoneLevel = null,
    int? AutoPowerOffMinutes = null);
