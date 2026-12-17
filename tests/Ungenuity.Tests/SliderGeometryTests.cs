using Avalonia;
using Ungenuity.App.Avalonia.Controls;

namespace Ungenuity.Tests;

public sealed class SliderGeometryTests
{
    [Theory]
    [InlineData(180.0, 30.0)]
    [InlineData(320.0, 30.0)]
    [InlineData(480.0, 28.0)]
    public void PrecisionSlider_Discrete0To5_RoundTripsWithinHalfPixel(double width, double height)
    {
        var slider = new PrecisionSlider
        {
            Minimum = 0.0,
            Maximum = 5.0,
            TickFrequency = 1.0,
            IsSnapToTickEnabled = true,
            IsBipolar = false,
            ShowDetentTicks = true,
            DetentStepCount = 5,
        };

        var bounds = new Size(width, height);
        (_, _, double trackY) = slider.GetTrackGeometry(bounds);

        foreach (double value in new[] { 0.0, 1.0, 2.0, 3.0, 4.0, 5.0 })
        {
            Point pt = slider.ValueToPoint(value, bounds);
            double roundTrippedValue = slider.PositionToValue(pt, bounds);
            double roundTrippedPos = slider.ValueToPosition(roundTrippedValue, bounds);

            Assert.Equal(value, roundTrippedValue, precision: 6);
            Assert.True(Math.Abs(roundTrippedPos - pt.X) <= 0.5, $"Pixel drift {Math.Abs(roundTrippedPos - pt.X)}px at value {value}");
            Assert.Equal(trackY, pt.Y);
        }

        // Exact midpoint (2.5) unsnapped maps within 0.5px
        double midX = slider.ValueToPosition(2.5, bounds);
        double unsnappedMid = slider.PositionToValue(new Point(midX, trackY), bounds, applySnap: false);
        Assert.Equal(2.5, unsnappedMid, precision: 6);
        Assert.True(Math.Abs(slider.ValueToPosition(unsnappedMid, bounds) - midX) <= 0.5);

        // Out-of-bounds clamping
        Assert.Equal(0.0, slider.PositionToValue(new Point(-25.0, trackY), bounds));
        Assert.Equal(5.0, slider.PositionToValue(new Point(width + 25.0, trackY), bounds));
    }

    [Theory]
    [InlineData(200.0, 30.0)]
    [InlineData(340.0, 30.0)]
    [InlineData(520.0, 28.0)]
    public void PrecisionSlider_Bipolar6Db_RoundTripsMinCenterAndMaxWithinHalfPixel(double width, double height)
    {
        var slider = new PrecisionSlider
        {
            Minimum = -6.0,
            Maximum = 6.0,
            ZeroValue = 0.0,
            TickFrequency = 1.0,
            IsSnapToTickEnabled = true,
            IsBipolar = true,
            ShowDetentTicks = true,
            DetentStepCount = 12,
        };

        var bounds = new Size(width, height);
        (double trackStart, double trackEnd, double trackY) = slider.GetTrackGeometry(bounds);

        // Min (-6), Center (0), Intermediate (+2), Max (+6)
        foreach (double value in new[] { -6.0, -3.0, 0.0, 2.0, 6.0 })
        {
            Point pt = slider.ValueToPoint(value, bounds);
            double roundTrippedValue = slider.PositionToValue(pt, bounds);
            double roundTrippedPos = slider.ValueToPosition(roundTrippedValue, bounds);

            Assert.Equal(value, roundTrippedValue, precision: 6);
            Assert.True(Math.Abs(roundTrippedPos - pt.X) <= 0.5);
        }

        Assert.Equal(trackStart, slider.ValueToPosition(-6.0, bounds), precision: 6);
        Assert.Equal((trackStart + trackEnd) / 2.0, slider.ValueToPosition(0.0, bounds), precision: 6);
        Assert.Equal(trackEnd, slider.ValueToPosition(6.0, bounds), precision: 6);

        // Snapping near +2.3 dB -> +2.0 dB
        double nearTwoX = slider.ValueToPosition(2.3, bounds);
        Assert.Equal(2.0, slider.PositionToValue(new Point(nearTwoX, trackY), bounds));
    }

    [Theory]
    [InlineData(36.0, 120.0)]
    [InlineData(36.0, 150.0)]
    [InlineData(40.0, 200.0)]
    public void VerticalEqSlider_RoundTripsMinCenterAndMaxWithinHalfPixel(double width, double height)
    {
        var slider = new VerticalEqSlider();
        var bounds = new Size(width, height);
        (double trackTop, double trackBottom, double centerX) = slider.GetTrackGeometry(bounds);

        foreach (double value in new[] { -12.0, -3.0, 0.0, 2.5, 5.0, 12.0 })
        {
            Point pt = slider.ValueToPoint(value, bounds);
            double roundTrippedValue = slider.PositionToValue(pt, bounds);
            double roundTrippedPos = slider.ValueToPosition(roundTrippedValue, bounds);

            Assert.Equal(value, roundTrippedValue, precision: 6);
            Assert.True(Math.Abs(roundTrippedPos - pt.Y) <= 0.5, $"Pixel drift {Math.Abs(roundTrippedPos - pt.Y)}px at value {value}");
            Assert.Equal(centerX, pt.X);
        }

        // Top is +12 dB, center is 0 dB, bottom is -12 dB
        Assert.Equal(trackTop, slider.ValueToPosition(12.0, bounds), precision: 6);
        Assert.Equal((trackTop + trackBottom) / 2.0, slider.ValueToPosition(0.0, bounds), precision: 6);
        Assert.Equal(trackBottom, slider.ValueToPosition(-12.0, bounds), precision: 6);

        // Snapping to 0.5 dB steps
        double nearHalfX = slider.ValueToPosition(3.6, bounds);
        Assert.Equal(3.5, slider.PositionToValue(new Point(centerX, nearHalfX), bounds));

        // Out-of-bounds clamping
        Assert.Equal(12.0, slider.PositionToValue(new Point(centerX, -20.0), bounds));
        Assert.Equal(-12.0, slider.PositionToValue(new Point(centerX, height + 20.0), bounds));
    }
}
