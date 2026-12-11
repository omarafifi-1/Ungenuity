using CloudControl.Core.Models;

namespace CloudControl.Audio.Windows.Endpoints;

public static class HeadsetEndpointMatcher
{
    public const string DefaultHeadsetNameToken = "HyperX Cloud III";
    public const string PlaybackConnectorToken = "Headphones";
    public const string CaptureConnectorToken = "Microphone";

    public static AudioEndpointInfo? FindBestMatch(
        IEnumerable<AudioEndpointInfo> endpoints,
        string headsetNameToken,
        string connectorToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(headsetNameToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectorToken);

        AudioEndpointInfo? exactNonDefault = null;
        AudioEndpointInfo? nameOnlyDefault = null;
        AudioEndpointInfo? nameOnlyNonDefault = null;

        foreach (var endpoint in endpoints)
        {
            if (string.IsNullOrWhiteSpace(endpoint.FriendlyName))
            {
                continue;
            }

            bool hasHeadsetName = endpoint.FriendlyName.Contains(headsetNameToken, StringComparison.OrdinalIgnoreCase);
            if (!hasHeadsetName)
            {
                continue;
            }

            bool hasConnector = endpoint.FriendlyName.Contains(connectorToken, StringComparison.OrdinalIgnoreCase);
            if (hasConnector)
            {
                if (endpoint.IsDefault)
                {
                    return endpoint;
                }

                exactNonDefault ??= endpoint;
            }
            else if (endpoint.IsDefault)
            {
                nameOnlyDefault ??= endpoint;
            }
            else
            {
                nameOnlyNonDefault ??= endpoint;
            }
        }

        return exactNonDefault ?? nameOnlyDefault ?? nameOnlyNonDefault;
    }
}
