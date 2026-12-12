using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Ungenuity.Core.Models;
using Wpf.Ui.Controls;

namespace Ungenuity.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isVisible = value is Visibility v && v == Visibility.Visible;
        return Invert ? !isVisible : isVisible;
    }
}

public sealed class BoolToInfoBarSeverityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToConnectionBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ConnectedBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush DisconnectedBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? ConnectedBrush : DisconnectedBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public sealed class ConnectionStateToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ConnectedBrush = CreateFrozenBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush StandbyBrush = CreateFrozenBrush(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush DisconnectedBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is HeadsetConnectionState state
            ? state switch
            {
                HeadsetConnectionState.Connected => ConnectedBrush,
                HeadsetConnectionState.Standby => StandbyBrush,
                _ => DisconnectedBrush,
            }
            : DisconnectedBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public sealed class EqualsParameterToBoolConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        AreEqual(value, parameter);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2)
        {
            return false;
        }

        return AreEqual(values[0], values[1]);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static bool AreEqual(object? left, object? right)
    {
        if (left is null || right is null ||
            ReferenceEquals(left, DependencyProperty.UnsetValue) ||
            ReferenceEquals(right, DependencyProperty.UnsetValue))
        {
            return false;
        }

        if (TryConvertToDouble(left, out double leftNum) && TryConvertToDouble(right, out double rightNum))
        {
            return Math.Abs(leftNum - rightNum) < 1e-6;
        }

        string? leftStr = System.Convert.ToString(left, CultureInfo.InvariantCulture);
        string? rightStr = System.Convert.ToString(right, CultureInfo.InvariantCulture);
        return string.Equals(leftStr, rightStr, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryConvertToDouble(object value, out double number)
    {
        switch (value)
        {
            case double d:
                number = d;
                return !double.IsNaN(d);
            case float f:
                number = f;
                return !float.IsNaN(f);
            case int i:
                number = i;
                return true;
            case long l:
                number = l;
                return true;
            case decimal m:
                number = (double)m;
                return true;
            case string s:
                return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            default:
                number = 0;
                return false;
        }
    }
}

public sealed class PeakLevelToMeterBrushConverter : IValueConverter
{
    private static readonly LinearGradientBrush LowLevelBrush = CreateFrozenGradient(
        (Color.FromRgb(0x16, 0xA3, 0x4A), 0.0),
        (Color.FromRgb(0x22, 0xC5, 0x5E), 1.0));

    private static readonly LinearGradientBrush MidLevelBrush = CreateFrozenGradient(
        (Color.FromRgb(0x22, 0xC5, 0x5E), 0.0),
        (Color.FromRgb(0x22, 0xC5, 0x5E), 0.65),
        (Color.FromRgb(0xF5, 0x9E, 0x0B), 1.0));

    private static readonly LinearGradientBrush HighLevelBrush = CreateFrozenGradient(
        (Color.FromRgb(0x22, 0xC5, 0x5E), 0.0),
        (Color.FromRgb(0x22, 0xC5, 0x5E), 0.55),
        (Color.FromRgb(0xF5, 0x9E, 0x0B), 0.80),
        (Color.FromRgb(0xE6, 0x39, 0x46), 1.0));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double level = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            _ => 0.0,
        };

        if (level > 85.0)
        {
            return HighLevelBrush;
        }

        if (level >= 65.0)
        {
            return MidLevelBrush;
        }

        return LowLevelBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static LinearGradientBrush CreateFrozenGradient(params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };

        foreach ((Color color, double offset) in stops)
        {
            brush.GradientStops.Add(new GradientStop(color, offset));
        }

        brush.Freeze();
        return brush;
    }
}
