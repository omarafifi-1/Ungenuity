using System.Globalization;
using CloudControl.App.Services;

namespace CloudControl.Tests;

public sealed class SidetoneCurveMapperTests
{
    [Theory]
    [InlineData(-50, 0)]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void UiPercentToDriverPercent_ClampsAndMapsExactBounds(int uiPercent, int expectedDriverPercent)
    {
        Assert.Equal(expectedDriverPercent, SidetoneCurveMapper.UiPercentToDriverPercent(uiPercent));
    }

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(200, 100)]
    public void DriverPercentToUiPercent_ClampsAndMapsExactBounds(int driverPercent, int expectedUiPercent)
    {
        Assert.Equal(expectedUiPercent, SidetoneCurveMapper.DriverPercentToUiPercent(driverPercent));
    }

    [Fact]
    public void UiPercentToDriverPercent_IsMonotonicAndPerceptuallyBoostsMidRange()
    {
        int previous = -1;
        for (int ui = 0; ui <= 100; ui++)
        {
            int mapped = SidetoneCurveMapper.UiPercentToDriverPercent(ui);
            Assert.InRange(mapped, 0, 100);
            Assert.True(mapped >= previous, $"Mapping decreased at UI={ui}: {mapped} < {previous}.");
            previous = mapped;
        }

        // Perceptual curve raises low-to-mid slider travel out of the faint <-25 dB region.
        Assert.True(SidetoneCurveMapper.UiPercentToDriverPercent(50) > 50);
        Assert.True(SidetoneCurveMapper.UiPercentToDriverPercent(25) > 25);
    }

    [Fact]
    public void InverseRoundTrip_PreservesBoundsAndStaysWithinTwoPercent()
    {
        Assert.Equal(0, SidetoneCurveMapper.DriverPercentToUiPercent(SidetoneCurveMapper.UiPercentToDriverPercent(0)));
        Assert.Equal(100, SidetoneCurveMapper.DriverPercentToUiPercent(SidetoneCurveMapper.UiPercentToDriverPercent(100)));

        for (int ui = 0; ui <= 100; ui++)
        {
            int driver = SidetoneCurveMapper.UiPercentToDriverPercent(ui);
            int roundTripped = SidetoneCurveMapper.DriverPercentToUiPercent(driver);
            Assert.InRange(Math.Abs(roundTripped - ui), 0, 2);
        }
    }

    [Fact]
    public void FormatDbFromUiPercent_FormatsBoundsAndUsesInvariantDecimalPoint()
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal("-60.0 dB", SidetoneCurveMapper.FormatDbFromUiPercent(0));
            Assert.Equal("-6.0 dB", SidetoneCurveMapper.FormatDbFromUiPercent(100));

            double midDb = SidetoneCurveMapper.EstimateDbFromUiPercent(50);
            Assert.InRange(midDb, -25.0, -10.0);
            Assert.Contains(".", SidetoneCurveMapper.FormatDbFromUiPercent(50), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
