namespace Ungenuity.Core.Models;

/// <summary>
/// Describes a headset driver's hardware sidetone gain range in dB or discrete steps, and whether
/// UI percentages should apply a perceptual power curve before sending to the driver.
/// </summary>
public sealed record SidetoneGainRange(
    double MinDb,
    double MaxDb,
    bool UsePerceptualCurve = false,
    int? DiscreteStepMax = null)
{
    public static SidetoneGainRange Cloud3WiredDefault { get; } =
        new(-60.0, -6.0, UsePerceptualCurve: true);

    public static SidetoneGainRange Symmetric6Db { get; } =
        new(-6.0, 6.0, UsePerceptualCurve: false);

    public static SidetoneGainRange DiscreteSteps0To5 { get; } =
        new(0.0, 5.0, UsePerceptualCurve: false, DiscreteStepMax: 5);
}
