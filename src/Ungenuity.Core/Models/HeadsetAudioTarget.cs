namespace Ungenuity.Core.Models;

public sealed record HeadsetAudioTarget(
    string EndpointNameToken,
    string PlaybackApoDeviceScope,
    string CaptureApoDeviceScope,
    string SpatialDeviceId)
{
    public static HeadsetAudioTarget Cloud3Wired { get; } = new(
        EndpointNameToken: "HyperX Cloud III",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud III",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III",
        SpatialDeviceId: @"HyperX Cloud III\Device\Headphones\Render");
}
