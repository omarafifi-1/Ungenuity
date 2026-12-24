using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests;

public sealed class HeadsetEndpointMatcherTests
{
    [Fact]
    public void FindBestMatch_SelectsHeadphonesAndMicrophoneSeparatelyAndPrefersDefault()
    {
        var playbackEndpoints = new[]
        {
            new AudioEndpointInfo("spk-1", "Speakers (Realtek Audio)", IsDefault: false),
            new AudioEndpointInfo("hx-pb-2", "Headphones (HyperX Cloud III)", IsDefault: false),
            new AudioEndpointInfo("hx-pb-1", "Headphones (2- HyperX Cloud III)", IsDefault: true),
        };

        var captureEndpoints = new[]
        {
            new AudioEndpointInfo("mic-1", "Microphone (Webcam)", IsDefault: true),
            new AudioEndpointInfo("hx-cap-1", "Microphone (HyperX Cloud III)", IsDefault: false),
        };

        AudioEndpointInfo? playbackMatch = HeadsetEndpointMatcher.FindBestMatch(
            playbackEndpoints,
            HeadsetEndpointMatcher.DefaultHeadsetNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);

        AudioEndpointInfo? captureMatch = HeadsetEndpointMatcher.FindBestMatch(
            captureEndpoints,
            HeadsetEndpointMatcher.DefaultHeadsetNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);

        Assert.NotNull(playbackMatch);
        Assert.Equal("hx-pb-1", playbackMatch.Id);

        Assert.NotNull(captureMatch);
        Assert.Equal("hx-cap-1", captureMatch.Id);
    }

    [Fact]
    public void FindBestMatch_FallsBackToHeadsetNameWhenConnectorIsLocalizedAndReturnsNullWhenAbsent()
    {
        var localizedPlayback = new[]
        {
            new AudioEndpointInfo("hx-loc", "Casque (HyperX Cloud III)", IsDefault: true),
        };

        AudioEndpointInfo? matched = HeadsetEndpointMatcher.FindBestMatch(
            localizedPlayback,
            HeadsetEndpointMatcher.DefaultHeadsetNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);

        Assert.NotNull(matched);
        Assert.Equal("hx-loc", matched.Id);

        AudioEndpointInfo? missing = HeadsetEndpointMatcher.FindBestMatch(
            [new AudioEndpointInfo("other", "Speakers (USB Audio)", IsDefault: true)],
            HeadsetEndpointMatcher.DefaultHeadsetNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);

        Assert.Null(missing);
    }

    [Fact]
    public void FindBestMatch_PreventsWiredAndWirelessEndpointNameCollisions()
    {
        var mixedEndpoints = new[]
        {
            new AudioEndpointInfo("w-1", "Headphones (HyperX Cloud III Wireless)", IsDefault: true),
            new AudioEndpointInfo("sw-1", "Headphones (2- HyperX Cloud III S Wireless)", IsDefault: false),
            new AudioEndpointInfo("s-1", "Headphones (HyperX Cloud III S)", IsDefault: false),
            new AudioEndpointInfo("wired-1", "Headphones (2- HyperX Cloud III)", IsDefault: false),
        };

        // Searching for Wired must NEVER match Wireless / S Wireless / S even when Wireless is default.
        AudioEndpointInfo? wiredMatch = HeadsetEndpointMatcher.FindBestMatch(
            mixedEndpoints,
            "HyperX Cloud III",
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(wiredMatch);
        Assert.Equal("wired-1", wiredMatch.Id);

        // Searching for Wireless must match only Wireless, never Wired or S Wireless.
        AudioEndpointInfo? wirelessMatch = HeadsetEndpointMatcher.FindBestMatch(
            mixedEndpoints,
            "HyperX Cloud III Wireless",
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(wirelessMatch);
        Assert.Equal("w-1", wirelessMatch.Id);

        // Searching for S Wireless must match only S Wireless.
        AudioEndpointInfo? sWirelessMatch = HeadsetEndpointMatcher.FindBestMatch(
            mixedEndpoints,
            "HyperX Cloud III S Wireless",
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(sWirelessMatch);
        Assert.Equal("sw-1", sWirelessMatch.Id);

        // When only Wireless is connected, Wired token must return null.
        AudioEndpointInfo? onlyWireless = HeadsetEndpointMatcher.FindBestMatch(
            [
                new AudioEndpointInfo("w-1", "Headphones (HyperX Cloud III Wireless)", IsDefault: true),
                new AudioEndpointInfo("sw-1", "Headphones (HyperX Cloud III S Wireless)", IsDefault: false),
                new AudioEndpointInfo("unparen", "Headphones HyperX Cloud III Wireless", IsDefault: false),
            ],
            "HyperX Cloud III",
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.Null(onlyWireless);
    }

    [Fact]
    public void FindBestMatch_MatchesByImmutableDeviceInterfaceFriendlyNameAcrossRenamedAndLocalizedEndpoints()
    {
        var endpoints = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}",
                "Headphones (HyperX Cloud III)", // misleading user rename on a Cloud III S Wireless!
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud III S Wireless"),
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}",
                "Lautsprecher (HyperX Cloud III Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud III Wireless"),
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{33333333-3333-3333-3333-333333333333}",
                "My Custom Headset",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud III"),
        };

        // Cloud3Wired matches ONLY "My Custom Headset" whose DeviceInterfaceFriendlyName is "HyperX Cloud III",
        // never the misleadingly renamed Cloud III S Wireless endpoint.
        AudioEndpointInfo? wired = HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            HeadsetAudioTarget.Cloud3Wired.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(wired);
        Assert.Equal("{33333333-3333-3333-3333-333333333333}", wired.EndpointGuid);

        // Localized German "Lautsprecher" matches Cloud3Wireless via DeviceInterfaceFriendlyName.
        AudioEndpointInfo? wireless = HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            HeadsetAudioTarget.Cloud3Wireless.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(wireless);
        Assert.Equal("{22222222-2222-2222-2222-222222222222}", wireless.EndpointGuid);

        // Cloud3SWireless matches the renamed endpoint via DeviceInterfaceFriendlyName.
        AudioEndpointInfo? sWireless = HeadsetEndpointMatcher.FindBestMatch(
            endpoints,
            HeadsetAudioTarget.Cloud3SWireless.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(sWireless);
        Assert.Equal("{11111111-1111-1111-1111-111111111111}", sWireless.EndpointGuid);
    }

    [Fact]
    public void FindBestMatch_MatchesUserRenamedAndLocalizedFallbackFriendlyNames()
    {
        var fallbackPlayback = new[]
        {
            new AudioEndpointInfo("pb-de", "Lautsprecher (HyperX Cloud III S Wireless)", IsDefault: false),
            new AudioEndpointInfo("pb-ren", "Gaming Audio (HyperX Cloud III S Wireless)", IsDefault: true),
        };

        var fallbackCapture = new[]
        {
            new AudioEndpointInfo("cap-de", "Mikrofon (HyperX Cloud III S Wireless)", IsDefault: true),
        };

        AudioEndpointInfo? playbackMatch = HeadsetEndpointMatcher.FindBestMatch(
            fallbackPlayback,
            HeadsetAudioTarget.Cloud3SWireless.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(playbackMatch);
        Assert.Equal("pb-ren", playbackMatch.Id);

        AudioEndpointInfo? captureMatch = HeadsetEndpointMatcher.FindBestMatch(
            fallbackCapture,
            HeadsetAudioTarget.Cloud3SWireless.EndpointNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);
        Assert.NotNull(captureMatch);
        Assert.Equal("cap-de", captureMatch.Id);
    }

    [Fact]
    public void FindBestMatch_MatchesKingstonCloud2Wireless_WithoutCollidingWithCloud3Models()
    {
        var playbackEndpoints = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}",
                "Headphones (HyperX Cloud III Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud III Wireless"),
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}",
                "Speakers (HyperX Cloud II Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud II Wireless"),
        };

        var captureEndpoints = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{cccccccc-cccc-cccc-cccc-cccccccccccc}",
                "Microphone (HyperX Cloud III Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud III Wireless"),
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{dddddddd-dddd-dddd-dddd-dddddddddddd}",
                "Microphone (HyperX Cloud II Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud II Wireless"),
        };

        AudioEndpointInfo? playback = HeadsetEndpointMatcher.FindBestMatch(
            playbackEndpoints,
            HeadsetAudioTarget.Cloud2WirelessKingston.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        Assert.NotNull(playback);
        Assert.Equal("{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}", playback.EndpointGuid);

        AudioEndpointInfo? capture = HeadsetEndpointMatcher.FindBestMatch(
            captureEndpoints,
            HeadsetAudioTarget.Cloud2WirelessKingston.EndpointNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);
        Assert.NotNull(capture);
        Assert.Equal("{dddddddd-dddd-dddd-dddd-dddddddddddd}", capture.EndpointGuid);
    }
}
