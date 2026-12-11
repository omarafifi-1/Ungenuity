using CloudControl.Audio.Windows.Endpoints;
using CloudControl.Core.Models;

namespace CloudControl.Tests;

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
}
