using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Windows.Endpoints;

public static class HeadsetEndpointMatcher
{
    public const string DefaultHeadsetNameToken = "HyperX Cloud III";
    public const string PlaybackConnectorToken = "Headphones";
    public const string SpeakersConnectorToken = "Speakers";
    public const string CaptureConnectorToken = "Microphone";

    public static string ResolvePlaybackConnectorToken(HeadsetAudioTarget audioTarget)
    {
        ArgumentNullException.ThrowIfNull(audioTarget);

        string scope = audioTarget.PlaybackApoDeviceScope?.Trim() ?? string.Empty;
        string token = audioTarget.EndpointNameToken?.Trim() ?? string.Empty;
        if (scope.Length > token.Length &&
            token.Length > 0 &&
            scope.EndsWith(token, StringComparison.OrdinalIgnoreCase))
        {
            string prefix = scope[..^token.Length].Trim();
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                return prefix;
            }
        }

        return PlaybackConnectorToken;
    }

    public static AudioEndpointInfo? FindBestMatch(
        IEnumerable<AudioEndpointInfo> endpoints,
        string headsetNameToken,
        string connectorToken)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(headsetNameToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectorToken);

        string normalizedToken = headsetNameToken.Trim();
        AudioEndpointInfo? interfaceDefaultWithConnector = null;
        AudioEndpointInfo? interfaceDefault = null;
        AudioEndpointInfo? interfaceWithConnector = null;
        AudioEndpointInfo? interfaceAny = null;

        AudioEndpointInfo? friendlyDefaultWithConnector = null;
        AudioEndpointInfo? exactNonDefault = null;
        AudioEndpointInfo? nameOnlyDefault = null;
        AudioEndpointInfo? nameOnlyNonDefault = null;

        foreach (var endpoint in endpoints)
        {
            if (!string.IsNullOrWhiteSpace(endpoint.DeviceInterfaceFriendlyName))
            {
                string normalizedInterface = StripNumericEnumerationPrefix(endpoint.DeviceInterfaceFriendlyName);
                if (!string.Equals(normalizedInterface, normalizedToken, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool hasConnectorInFriendly = !string.IsNullOrWhiteSpace(endpoint.FriendlyName) &&
                    endpoint.FriendlyName.Contains(connectorToken, StringComparison.OrdinalIgnoreCase);

                if (endpoint.IsDefault && hasConnectorInFriendly)
                {
                    interfaceDefaultWithConnector ??= endpoint;
                }
                else if (endpoint.IsDefault)
                {
                    interfaceDefault ??= endpoint;
                }
                else if (hasConnectorInFriendly)
                {
                    interfaceWithConnector ??= endpoint;
                }
                else
                {
                    interfaceAny ??= endpoint;
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(endpoint.FriendlyName))
            {
                continue;
            }

            if (!MatchesExactDeviceName(endpoint.FriendlyName, normalizedToken, out string connectorPart))
            {
                continue;
            }

            bool hasConnector = connectorPart.Contains(connectorToken, StringComparison.OrdinalIgnoreCase);
            if (hasConnector)
            {
                if (endpoint.IsDefault)
                {
                    friendlyDefaultWithConnector ??= endpoint;
                }
                else
                {
                    exactNonDefault ??= endpoint;
                }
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

        return interfaceDefaultWithConnector
            ?? interfaceDefault
            ?? interfaceWithConnector
            ?? interfaceAny
            ?? friendlyDefaultWithConnector
            ?? exactNonDefault
            ?? nameOnlyDefault
            ?? nameOnlyNonDefault;
    }

    internal static bool MatchesExactDeviceName(
        string friendlyName,
        string headsetNameToken,
        out string connectorPart)
    {
        connectorPart = string.Empty;
        if (string.IsNullOrWhiteSpace(friendlyName) || string.IsNullOrWhiteSpace(headsetNameToken))
        {
            return false;
        }

        string trimmedName = friendlyName.Trim();
        string trimmedToken = headsetNameToken.Trim();

        if (TryExtractTrailingParenthesizedDevice(trimmedName, out string prefix, out string insideParens))
        {
            string normalizedDevice = StripNumericEnumerationPrefix(insideParens);
            if (string.Equals(normalizedDevice, trimmedToken, StringComparison.OrdinalIgnoreCase))
            {
                connectorPart = prefix;
                return true;
            }

            return false;
        }

        string normalizedFull = StripNumericEnumerationPrefix(trimmedName);
        if (string.Equals(normalizedFull, trimmedToken, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (normalizedFull.Length > trimmedToken.Length &&
            normalizedFull.EndsWith(trimmedToken, StringComparison.OrdinalIgnoreCase))
        {
            int tokenStart = normalizedFull.Length - trimmedToken.Length;
            char preceding = normalizedFull[tokenStart - 1];
            if (char.IsWhiteSpace(preceding) || preceding == '-')
            {
                connectorPart = normalizedFull[..tokenStart].TrimEnd(' ', '\t', '-');
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractTrailingParenthesizedDevice(
        string trimmedName,
        out string prefix,
        out string insideParens)
    {
        prefix = string.Empty;
        insideParens = string.Empty;

        if (!trimmedName.EndsWith(')'))
        {
            return false;
        }

        int depth = 0;
        for (int i = trimmedName.Length - 1; i >= 0; i--)
        {
            char c = trimmedName[i];
            if (c == ')')
            {
                depth++;
            }
            else if (c == '(')
            {
                depth--;
                if (depth == 0)
                {
                    prefix = trimmedName[..i].Trim();
                    insideParens = trimmedName[(i + 1)..^1].Trim();
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripNumericEnumerationPrefix(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan().Trim();
        int idx = 0;
        while (idx < span.Length && char.IsDigit(span[idx]))
        {
            idx++;
        }

        if (idx > 0 && idx < span.Length && span[idx] == '-')
        {
            return span[(idx + 1)..].TrimStart().ToString();
        }

        return span.ToString();
    }
}
