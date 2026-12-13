namespace Ungenuity.Core.Models;

public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    bool IsDefault,
    string? DeviceInterfaceFriendlyName = null,
    string? EndpointGuid = null)
{
    public string? EndpointGuid { get; init; } =
        !string.IsNullOrWhiteSpace(EndpointGuid)
            ? NormalizeEndpointGuid(EndpointGuid)
            : ExtractEndpointGuid(Id);

    public static string? ExtractEndpointGuid(string? mmDeviceId)
    {
        if (string.IsNullOrWhiteSpace(mmDeviceId))
        {
            return null;
        }

        string trimmed = mmDeviceId.Trim();
        int separatorIndex = trimmed.LastIndexOf("}.{", StringComparison.Ordinal);
        if (separatorIndex <= 0 || !trimmed.StartsWith('{'))
        {
            return null;
        }

        string guidPart = trimmed[(separatorIndex + 2)..];
        return Guid.TryParseExact(guidPart, "B", out Guid parsed)
            ? parsed.ToString("B")
            : null;
    }

    public static string? NormalizeEndpointGuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Guid.TryParse(value.Trim(), out Guid parsed)
            ? parsed.ToString("B")
            : null;
    }

    public static bool IsMmDeviceId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        return trimmed.StartsWith('{') &&
               trimmed.Contains("}.{", StringComparison.Ordinal) &&
               ExtractEndpointGuid(trimmed) is not null;
    }
}
