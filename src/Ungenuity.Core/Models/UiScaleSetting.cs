namespace Ungenuity.Core.Models;

public sealed record UiScaleOption(string Value, string Label, double? ExplicitFactor);

public static class UiScaleSetting
{
    public const string Auto = "Auto";
    public const string Scale100 = "100%";
    public const string Scale125 = "125%";
    public const string Scale150 = "150%";
    public const string Scale175 = "175%";

    public static IReadOnlyList<UiScaleOption> Options { get; } =
    [
        new(Auto, "Auto", null),
        new(Scale100, "100%", 1.0),
        new(Scale125, "125%", 1.25),
        new(Scale150, "150%", 1.5),
        new(Scale175, "175%", 1.75),
    ];

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Auto;
        }

        string trimmed = value.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "auto" => Auto,
            "100%" or "100" or "1" or "1.0" or "1.00" => Scale100,
            "125%" or "125" or "1.25" => Scale125,
            "150%" or "150" or "1.5" or "1.50" => Scale150,
            "175%" or "175" or "1.75" => Scale175,
            _ => Auto,
        };
    }

    public static UiScaleOption ResolveOption(string? value)
    {
        string normalized = Normalize(value);
        for (int i = 0; i < Options.Count; i++)
        {
            if (string.Equals(Options[i].Value, normalized, StringComparison.Ordinal))
            {
                return Options[i];
            }
        }

        return Options[0];
    }

    public static double? TryGetExplicitScaleFactor(string? value) =>
        ResolveOption(value).ExplicitFactor;
}
