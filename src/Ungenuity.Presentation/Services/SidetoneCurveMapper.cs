using System.Globalization;
using Ungenuity.Core.Models;

namespace Ungenuity.Presentation.Services;

/// <summary>
/// Maps between UI sidetone slider values (0..100%) and hardware driver levels (0..100%),
/// applying either a perceptual power curve (e.g. Cloud III Wired -60..-6 dB) or linear scaling
/// (e.g. Cloud III S Wireless -6..+6 dB) according to <see cref="SidetoneGainRange"/>.
/// </summary>
public static class SidetoneCurveMapper
{
    public const double MinDb = -60.0;
    public const double MaxDb = -6.0;
    public const double CurveExponent = 0.40;

    /// <summary>
    /// Maps a UI slider percentage (0..100) to the hardware driver percentage (0..100)
    /// using the default perceptual power curve.
    /// </summary>
    public static int UiPercentToDriverPercent(int uiPercent) =>
        UiPercentToDriverPercent(uiPercent, SidetoneGainRange.Cloud3WiredDefault);

    /// <summary>
    /// Maps a UI slider percentage (0..100) to the hardware driver percentage (0..100)
    /// using the supplied <see cref="SidetoneGainRange"/> curve mode.
    /// </summary>
    public static int UiPercentToDriverPercent(int uiPercent, SidetoneGainRange? gainRange)
    {
        int clamped = Math.Clamp(uiPercent, 0, 100);
        if (gainRange is { UsePerceptualCurve: false })
        {
            return clamped;
        }

        if (clamped == 0)
        {
            return 0;
        }

        if (clamped == 100)
        {
            return 100;
        }

        double normalized = clamped / 100.0;
        int driverPercent = (int)Math.Round(
            Math.Pow(normalized, CurveExponent) * 100.0,
            MidpointRounding.AwayFromZero);

        return Math.Clamp(driverPercent, 0, 100);
    }

    /// <summary>
    /// Inverse mapping from hardware driver percentage (0..100) back to UI slider percentage (0..100)
    /// using the default perceptual power curve.
    /// </summary>
    public static int DriverPercentToUiPercent(int driverPercent) =>
        DriverPercentToUiPercent(driverPercent, SidetoneGainRange.Cloud3WiredDefault);

    /// <summary>
    /// Inverse mapping from hardware driver percentage (0..100) back to UI slider percentage (0..100)
    /// using the supplied <see cref="SidetoneGainRange"/> curve mode.
    /// </summary>
    public static int DriverPercentToUiPercent(int driverPercent, SidetoneGainRange? gainRange)
    {
        int clamped = Math.Clamp(driverPercent, 0, 100);
        if (gainRange is { UsePerceptualCurve: false })
        {
            return clamped;
        }

        if (clamped == 0)
        {
            return 0;
        }

        if (clamped == 100)
        {
            return 100;
        }

        double normalized = clamped / 100.0;
        int uiPercent = (int)Math.Round(
            Math.Pow(normalized, 1.0 / CurveExponent) * 100.0,
            MidpointRounding.AwayFromZero);

        return Math.Clamp(uiPercent, 0, 100);
    }

    /// <summary>
    /// Estimates the hardware sidetone gain in dB (-60..-6 dB) from a driver percentage (0..100).
    /// </summary>
    public static double EstimateDbFromDriverPercent(int driverPercent) =>
        EstimateDbFromDriverPercent(driverPercent, SidetoneGainRange.Cloud3WiredDefault);

    /// <summary>
    /// Estimates the hardware sidetone gain in dB from a driver percentage (0..100) using <paramref name="gainRange"/>.
    /// </summary>
    public static double EstimateDbFromDriverPercent(int driverPercent, SidetoneGainRange? gainRange)
    {
        SidetoneGainRange range = gainRange ?? SidetoneGainRange.Cloud3WiredDefault;
        int clamped = Math.Clamp(driverPercent, 0, 100);
        return range.MinDb + (clamped / 100.0) * (range.MaxDb - range.MinDb);
    }

    /// <summary>
    /// Estimates the resulting hardware sidetone gain in dB (-60..-6 dB) from a UI slider percentage (0..100).
    /// </summary>
    public static double EstimateDbFromUiPercent(int uiPercent) =>
        EstimateDbFromUiPercent(uiPercent, SidetoneGainRange.Cloud3WiredDefault);

    /// <summary>
    /// Estimates the resulting hardware sidetone gain in dB from a UI slider percentage (0..100) using <paramref name="gainRange"/>.
    /// </summary>
    public static double EstimateDbFromUiPercent(int uiPercent, SidetoneGainRange? gainRange) =>
        EstimateDbFromDriverPercent(UiPercentToDriverPercent(uiPercent, gainRange), gainRange);

    /// <summary>
    /// Formats the estimated hardware sidetone gain in dB with invariant culture formatting.
    /// </summary>
    public static string FormatDbFromUiPercent(int uiPercent) =>
        FormatDbFromUiPercent(uiPercent, SidetoneGainRange.Cloud3WiredDefault);

    /// <summary>
    /// Formats the estimated hardware sidetone gain in dB with invariant culture formatting using <paramref name="gainRange"/>.
    /// </summary>
    public static string FormatDbFromUiPercent(int uiPercent, SidetoneGainRange? gainRange)
    {
        SidetoneGainRange range = gainRange ?? SidetoneGainRange.Cloud3WiredDefault;
        if (range.DiscreteStepMax is int maxStep and > 0)
        {
            int step = (int)Math.Round(
                Math.Clamp(uiPercent, 0, 100) * maxStep / 100.0,
                MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"Level {Math.Clamp(step, 0, maxStep)} / {maxStep}");
        }

        double db = EstimateDbFromUiPercent(uiPercent, range);
        if (Math.Abs(db) < 0.05)
        {
            db = 0.0;
        }

        if (range.MaxDb > 0.0 && db > 0.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"+{db:0.0} dB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{db:0.0} dB");
    }
}
