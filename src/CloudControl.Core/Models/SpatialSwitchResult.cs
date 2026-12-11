namespace CloudControl.Core.Models;

public sealed record SpatialSwitchResult(
    bool Succeeded,
    SpatialMode RequestedMode,
    string? ExecutablePath = null,
    int? ExitCode = null,
    string? ErrorMessage = null);
