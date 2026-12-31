using Ungenuity.Audio.Windows.Endpoints;
using Ungenuity.Core.Models;

namespace Ungenuity.Tests.Windows;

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

    [Fact]
    public void EndpointMatcher_MatchesLocalizedNorwegianCloudAlphaWirelessEndpoints()
    {
        var playback = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{8932918e-2511-4d9b-8966-dec4252c6bf5}",
                "Hodetelefoner (HyperX Cloud Alpha Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless"),
        };

        var capture = new[]
        {
            new AudioEndpointInfo(
                "{0.0.1.00000000}.{693d119c-c835-4e43-885a-459825b2fddd}",
                "Mikrofon (HyperX Cloud Alpha Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud Alpha Wireless"),
        };

        AudioEndpointInfo? pbMatch = HeadsetEndpointMatcher.FindBestMatch(
            playback,
            HeadsetAudioTarget.CloudAlphaWireless.EndpointNameToken,
            HeadsetEndpointMatcher.PlaybackConnectorToken);
        AudioEndpointInfo? capMatch = HeadsetEndpointMatcher.FindBestMatch(
            capture,
            HeadsetAudioTarget.CloudAlphaWireless.EndpointNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);

        Assert.NotNull(pbMatch);
        Assert.Equal("{8932918e-2511-4d9b-8966-dec4252c6bf5}", pbMatch.EndpointGuid);
        Assert.NotNull(capMatch);
        Assert.Equal("{693d119c-c835-4e43-885a-459825b2fddd}", capMatch.EndpointGuid);
    }

    [Fact]
    public void ResolvePlaybackConnectorToken_MatchesTargetScopePrefix()
    {
        Assert.Equal(
            HeadsetEndpointMatcher.SpeakersConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud2WirelessHp));
        Assert.Equal(
            HeadsetEndpointMatcher.SpeakersConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud2WirelessKingston));
        Assert.Equal(
            HeadsetEndpointMatcher.SpeakersConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud3SWireless));

        Assert.Equal(
            HeadsetEndpointMatcher.PlaybackConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud3Wired));
        Assert.Equal(
            HeadsetEndpointMatcher.PlaybackConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud3Wireless));
        Assert.Equal(
            HeadsetEndpointMatcher.PlaybackConnectorToken,
            HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.CloudAlphaWireless));
    }

    [Fact]
    public void FindBestMatch_MatchesHpCloud2WirelessSpeakersAndMicrophoneEndpoints()
    {
        var playbackEndpoints = new[]
        {
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{10101010-1010-1010-1010-101010101010}",
                "Headphones (HyperX Cloud III Wireless)",
                IsDefault: true,
                DeviceInterfaceFriendlyName: "HyperX Cloud III Wireless"),
            new AudioEndpointInfo(
                "{0.0.0.00000000}.{20202020-2020-2020-2020-202020202020}",
                "Speakers (HyperX Cloud II Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud II Wireless"),
        };

        var captureEndpoints = new[]
        {
            new AudioEndpointInfo(
                "{0.0.1.00000000}.{30303030-3030-3030-3030-303030303030}",
                "Microphone (HyperX Cloud II Wireless)",
                IsDefault: false,
                DeviceInterfaceFriendlyName: "HyperX Cloud II Wireless"),
        };

        string playbackConnector = HeadsetEndpointMatcher.ResolvePlaybackConnectorToken(HeadsetAudioTarget.Cloud2WirelessHp);
        Assert.Equal("Speakers", playbackConnector);

        AudioEndpointInfo? playback = HeadsetEndpointMatcher.FindBestMatch(
            playbackEndpoints,
            HeadsetAudioTarget.Cloud2WirelessHp.EndpointNameToken,
            playbackConnector);
        Assert.NotNull(playback);
        Assert.Equal("{20202020-2020-2020-2020-202020202020}", playback.EndpointGuid);

        AudioEndpointInfo? capture = HeadsetEndpointMatcher.FindBestMatch(
            captureEndpoints,
            HeadsetAudioTarget.Cloud2WirelessHp.EndpointNameToken,
            HeadsetEndpointMatcher.CaptureConnectorToken);
        Assert.NotNull(capture);
        Assert.Equal("{30303030-3030-3030-3030-303030303030}", capture.EndpointGuid);

        // Fallback matching when DeviceInterfaceFriendlyName is absent still prefers Speakers over bare name.
        var fallbackPlayback = new[]
        {
            new AudioEndpointInfo("generic", "Audio (HyperX Cloud II Wireless)", IsDefault: false),
            new AudioEndpointInfo("speakers", "Speakers (HyperX Cloud II Wireless)", IsDefault: false),
        };
        AudioEndpointInfo? fallbackMatch = HeadsetEndpointMatcher.FindBestMatch(
            fallbackPlayback,
            HeadsetAudioTarget.Cloud2WirelessHp.EndpointNameToken,
            playbackConnector);
        Assert.NotNull(fallbackMatch);
        Assert.Equal("speakers", fallbackMatch.Id);

        using var service = new WindowsAudioEndpointService();
        service.SetAudioTarget(HeadsetAudioTarget.Cloud2WirelessHp);
        Assert.Equal("Speakers", service.PlaybackConnectorToken);
    }
}
