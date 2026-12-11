namespace CloudControl.Core.Models;

public sealed record AudioVolumeChangedEventArgs(
    string EndpointId,
    bool IsCapture,
    float MasterVolumeScalar,
    bool Muted);
