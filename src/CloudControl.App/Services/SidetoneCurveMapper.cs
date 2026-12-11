using System.Globalization;

namespace CloudControl.App.Services;

/// <summary>
/// Perceptual curve mapper between UI sidetone slider values (0..100%) and hardware driver
/// levels (0..100%, mapped by the driver to 0xC4..0xFA / -60..-6 dB).
/// </summary>
public static class SidetoneCurveMapper
{
    public const double MinDb = -60.0;
    public const double MaxDb = -6.0;
    public const double CurveExponent = 0.40;

    /// <summary>
    /// Maps a UI slider percentage (0..100) to the hardware driver percentage (0..100)
    /// using a perceptual power curve so low-to-mid slider travel remains audibly responsive.
    /// </summary>
    public static int UiPercentToDriverPercent(int uiPercent)
    {
        int clamped = Math.Clamp(uiPercent, 0, 100);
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
    /// Inverse mapping from hardware driver percentage (0..100) back to UI slider percentage (0..100).
    /// </summary>
    public static int DriverPercentToUiPercent(int driverPercent)
    {
        int clamped = Math.Clamp(driverPercent, 0, 100);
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
    public static double EstimateDbFromDriverPercent(int driverPercent)
    {
        int clamped = Math.Clamp(driverPercent, 0, 100);
        return MinDb + (clamped / 100.0) * (MaxDb - MinDb);
    }

    /// <summary>
    /// Estimates the resulting hardware sidetone gain in dB (-60..-6 dB) from a UI slider percentage (0..100).
    /// </summary>
    public static double EstimateDbFromUiPercent(int uiPercent) =>
        EstimateDbFromDriverPercent(UiPercentToDriverPercent(uiPercent));

    /// <summary>
    /// Formats the estimated hardware sidetone gain in dB with invariant culture formatting.
    /// </summary>
    public static string FormatDbFromUiPercent(int uiPercent) =>
        string.Create(CultureInfo.InvariantCulture, $"{EstimateDbFromUiPercent(uiPercent):0.0} dB");
}
