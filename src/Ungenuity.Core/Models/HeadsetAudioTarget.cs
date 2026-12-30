using System.Diagnostics.CodeAnalysis;

namespace Ungenuity.Core.Models;

public sealed record HeadsetAudioTarget(
    string EndpointNameToken,
    string PlaybackApoDeviceScope,
    string CaptureApoDeviceScope,
    string SpatialDeviceId,
    int VendorId = 0,
    [AllowNull] IReadOnlyList<int> ProductIds = null)
{
    private readonly int[] _productIds = ProductIds is { Count: > 0 } ? [.. ProductIds] : [];

    [AllowNull]
    public IReadOnlyList<int> ProductIds
    {
        get => _productIds;
        init => _productIds = value is { Count: > 0 } ? [.. value] : [];
    }

    public bool MatchesUsbDevice(int vendorId, int productId) =>
        VendorId != 0 && VendorId == vendorId && _productIds.Contains(productId);

    public bool Equals(HeadsetAudioTarget? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return string.Equals(EndpointNameToken, other.EndpointNameToken, StringComparison.Ordinal) &&
               string.Equals(PlaybackApoDeviceScope, other.PlaybackApoDeviceScope, StringComparison.Ordinal) &&
               string.Equals(CaptureApoDeviceScope, other.CaptureApoDeviceScope, StringComparison.Ordinal) &&
               string.Equals(SpatialDeviceId, other.SpatialDeviceId, StringComparison.Ordinal) &&
               VendorId == other.VendorId &&
               _productIds.AsSpan().SequenceEqual(other._productIds);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(EndpointNameToken, StringComparer.Ordinal);
        hash.Add(PlaybackApoDeviceScope, StringComparer.Ordinal);
        hash.Add(CaptureApoDeviceScope, StringComparer.Ordinal);
        hash.Add(SpatialDeviceId, StringComparer.Ordinal);
        hash.Add(VendorId);
        foreach (int productId in _productIds)
        {
            hash.Add(productId);
        }

        return hash.ToHashCode();
    }

    public static HeadsetAudioTarget Cloud3Wired { get; } = new(
        EndpointNameToken: "HyperX Cloud III",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud III",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III",
        SpatialDeviceId: @"HyperX Cloud III\Device\Headphones\Render",
        VendorId: 0x03F0,
        ProductIds: [0x089D, 0x03CC, 0x0ACE]);

    public static HeadsetAudioTarget Cloud3Wireless { get; } = new(
        EndpointNameToken: "HyperX Cloud III Wireless",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud III Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III Wireless",
        SpatialDeviceId: @"HyperX Cloud III Wireless\Device\Headphones\Render",
        VendorId: 0x03F0,
        ProductIds: [0x05B7, 0x0C9D, 0x0FCC]);

    public static HeadsetAudioTarget Cloud3SWireless { get; } = new(
        EndpointNameToken: "HyperX Cloud III S Wireless",
        PlaybackApoDeviceScope: "Speakers HyperX Cloud III S Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud III S Wireless",
        SpatialDeviceId: @"HyperX Cloud III S Wireless\Device\Speakers\Render",
        VendorId: 0x03F0,
        ProductIds: [0x06BE, 0x02CC]);

    public static HeadsetAudioTarget CloudAlphaWireless { get; } = new(
        EndpointNameToken: "HyperX Cloud Alpha Wireless",
        PlaybackApoDeviceScope: "Headphones HyperX Cloud Alpha Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud Alpha Wireless",
        SpatialDeviceId: @"HyperX Cloud Alpha Wireless\Device\Headphones\Render",
        VendorId: 0x03F0,
        ProductIds: [0x098D]);

    public static HeadsetAudioTarget Cloud2WirelessKingston { get; } = new(
        EndpointNameToken: "HyperX Cloud II Wireless",
        PlaybackApoDeviceScope: "Speakers HyperX Cloud II Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud II Wireless",
        SpatialDeviceId: @"HyperX Cloud II Wireless\Device\Speakers\Render",
        VendorId: 0x0951,
        ProductIds: [0x1718]);

    public static HeadsetAudioTarget Cloud2WirelessHp { get; } = new(
        EndpointNameToken: "HyperX Cloud II Wireless",
        PlaybackApoDeviceScope: "Speakers HyperX Cloud II Wireless",
        CaptureApoDeviceScope: "Microphone HyperX Cloud II Wireless",
        SpatialDeviceId: @"HyperX Cloud II Wireless\Device\Speakers\Render",
        VendorId: 0x03F0,
        ProductIds: [0x018B]);
}
