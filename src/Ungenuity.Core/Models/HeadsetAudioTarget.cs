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

    public static HeadsetAudioTarget Cloud3Wireless { get; } = new(
        EndpointNameToken: "HyperX Cloud III Wireless",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud III Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III Wireless",
        SpatialDeviceId: @"HyperX Cloud III Wireless\Device\Headphones\Render");

    public static HeadsetAudioTarget Cloud3SWireless { get; } = new(
        EndpointNameToken: "HyperX Cloud III S Wireless",
        PlaybackApoDeviceScope: "Speakers HyperX Cloud III S Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III S Wireless",
        SpatialDeviceId: @"HyperX Cloud III S Wireless\Device\Speakers\Render");

    public static HeadsetAudioTarget CloudAlphaWireless { get; } = new(
        EndpointNameToken: "HyperX Cloud Alpha Wireless",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud Alpha Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud Alpha Wireless",
        SpatialDeviceId: @"HyperX Cloud Alpha Wireless\Device\Headphones\Render");

    public static HeadsetAudioTarget Cloud2WirelessKingston { get; } = new(
        EndpointNameToken: "HyperX Cloud II Wireless",
        PlaybackApoDeviceScope: "Speakers HyperX Cloud II Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud II Wireless",
        SpatialDeviceId: @"HyperX Cloud II Wireless\Device\Speakers\Render");
}
