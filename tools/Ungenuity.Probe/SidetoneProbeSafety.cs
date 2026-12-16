using System.Globalization;
using Ungenuity.Hardware.Hid.Protocols;

namespace Ungenuity.Probe;

internal enum SidetoneProbeModel
{
    Cloud3Wireless,
    Cloud3SWireless,
}

internal static class SidetoneProbeSafety
{
    public const int Cloud3WirelessMinSafe = 0;
    public const int Cloud3WirelessMinWithAllowNegative = -6;
    public const int Cloud3WirelessMax = 10;

    public const int Cloud3SMin = -12;
    public const int Cloud3SMax = 12;

    public const int SetToFirstGetDelayMs = 500;
    public const int FirstToSecondGetDelayMs = 250;
    public const int RestoreMaxAttempts = 3;

    private static readonly int[] Cloud3WirelessGuidedSteps = [0, 1, 2, 3, 4, 5, 6];
    private static readonly int[] Cloud3WirelessOptionalNegativeSteps = [-1, -2, -4, -5, -6];
    private static readonly int[] Cloud3SGuidedSteps = [-6, -3, 0, 3, 6];
    private static readonly int[] Cloud3SOptionalEdgeSteps = [-7, 7];

    public static bool TryDetectModel(ushort productId, out SidetoneProbeModel model)
    {
        if (Cloud3SWirelessPacketBuilder.ProductIds.Contains(productId))
        {
            model = SidetoneProbeModel.Cloud3SWireless;
            return true;
        }

        if (Cloud3WirelessPacketBuilder.ProductIds.Contains(productId))
        {
            model = SidetoneProbeModel.Cloud3Wireless;
            return true;
        }

        model = default;
        return false;
    }

    public static bool IsWriteProbingSupported(SidetoneProbeModel model) =>
        model is SidetoneProbeModel.Cloud3Wireless or SidetoneProbeModel.Cloud3SWireless;

    public static IReadOnlyList<int> GetGuidedSteps(SidetoneProbeModel model) => model switch
    {
        SidetoneProbeModel.Cloud3Wireless => Cloud3WirelessGuidedSteps,
        SidetoneProbeModel.Cloud3SWireless => Cloud3SGuidedSteps,
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    public static IReadOnlyList<int> GetOptionalEdgeSteps(SidetoneProbeModel model) => model switch
    {
        SidetoneProbeModel.Cloud3Wireless => Cloud3WirelessOptionalNegativeSteps,
        SidetoneProbeModel.Cloud3SWireless => Cloud3SOptionalEdgeSteps,
        _ => throw new ArgumentOutOfRangeException(nameof(model)),
    };

    public static bool TryValidateTestValue(
        SidetoneProbeModel model,
        int value,
        bool allowNegative,
        out string? error)
    {
        error = null;

        switch (model)
        {
            case SidetoneProbeModel.Cloud3Wireless:
                if (!allowNegative && value < Cloud3WirelessMinSafe)
                {
                    error =
                        $"Refusing negative value {value} on Cloud III Wireless (0x88/0x05): " +
                        "negative signed bytes wrap around in two's complement (e.g. -1 = 0xFF = 255) and could blast max sidetone volume if the firmware expects unsigned gain. " +
                        $"Safe default range is {Cloud3WirelessMinSafe}..{Cloud3WirelessMax}; pass --allow-negative to permit {Cloud3WirelessMinWithAllowNegative}..{Cloud3WirelessMax}.";
                    return false;
                }

                int minWireless = allowNegative ? Cloud3WirelessMinWithAllowNegative : Cloud3WirelessMinSafe;
                if (value < minWireless || value > Cloud3WirelessMax)
                {
                    error =
                        $"Value {value} is outside safe Cloud III Wireless probe bounds ({minWireless}..{Cloud3WirelessMax}).";
                    return false;
                }

                return true;

            case SidetoneProbeModel.Cloud3SWireless:
                if (value < Cloud3SMin || value > Cloud3SMax)
                {
                    error =
                        $"Value {value} is outside safe Cloud III S Wireless probe bounds ({Cloud3SMin}..{Cloud3SMax}).";
                    return false;
                }

                return true;

            default:
                error = $"Unsupported sidetone probe model '{model}'.";
                return false;
        }
    }

    public static byte ToWireByte(int value)
    {
        if (value is < sbyte.MinValue or > sbyte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), $"Value {value} cannot fit in a signed byte.");
        }

        return unchecked((byte)(sbyte)value);
    }

    public static string FormatRawByte(byte raw) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"0x{raw:X2} (unsigned={raw}, signed={unchecked((sbyte)raw)})");

    public static string ClassifyReadback(byte sent, byte? readback, byte? previousReadback)
    {
        if (!readback.HasValue)
        {
            return "TIMEOUT";
        }

        if (readback.Value == sent)
        {
            return "MATCH";
        }

        if (previousReadback.HasValue && readback.Value == previousReadback.Value)
        {
            return "UNCHANGED";
        }

        return "CLAMPED/CHANGED";
    }

    public static string? NormalizeAudibleNote(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return null;
        }

        string trimmed = rawInput.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "l" => "louder",
            "q" => "quieter",
            "s" => "same",
            "n" => "no sidetone",
            _ => trimmed,
        };
    }
}
