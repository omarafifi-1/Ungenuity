using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Ungenuity.App.Avalonia.Controls;
using Ungenuity.Core.Models;
using Ungenuity.Presentation.ViewModels;

namespace Ungenuity.App.Avalonia.Converters;

public sealed class IntEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int current && TryParseInt(parameter, out int target))
        {
            return current == target;
        }

        return false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && TryParseInt(parameter, out int target))
        {
            return target;
        }

        return BindingOperations.DoNothing;
    }

    private static bool TryParseInt(object? parameter, out int result)
    {
        switch (parameter)
        {
            case int i:
                result = i;
                return true;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed):
                result = parsed;
                return true;
            default:
                result = 0;
                return false;
        }
    }
}

public sealed class EqStatusKindToToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            EqStatusKind.ApoActive => StatusPillTone.Success,
            EqStatusKind.HardwareEq => StatusPillTone.Info,
            EqStatusKind.Bypassed => StatusPillTone.Warning,
            _ => StatusPillTone.Muted,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class BatteryStateToToneConverter : IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isBatteryLow = values.Count > 0 && values[0] is true;
        bool isStandby = values.Count > 1 && values[1] is true;
        bool isCharging = values.Count > 2 && values[2] is true;

        if (isBatteryLow)
        {
            return StatusPillTone.Warning;
        }

        if (isStandby)
        {
            return StatusPillTone.Muted;
        }

        return isCharging ? StatusPillTone.Success : StatusPillTone.Info;
    }
}

public sealed class BatteryIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isCharging = value is true;
        string key = isCharging ? "IconBatteryCharging" : "IconBattery";
        return Application.Current?.FindResource(key) as Geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class ConnectionStateToBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string key = value switch
        {
            HeadsetConnectionState.Connected => "StatusSuccess",
            HeadsetConnectionState.Standby => "StatusWarning",
            _ => "TextMuted",
        };

        return Application.Current?.FindResource(key) as IBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class BoolToOpacityConverter : IValueConverter
{
    public double TrueOpacity { get; set; } = 1.0;
    public double FalseOpacity { get; set; } = 0.42;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? TrueOpacity : FalseOpacity;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class BoolToMicMuteToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? StatusPillTone.Warning : StatusPillTone.Success;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class BoolToMicMuteLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "Mic Muted" : "Live";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class SpatialModeToIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string key = value switch
        {
            SpatialMode.DtsHeadphoneX => "IconSpatial",
            SpatialMode.WindowsSonic => "IconSpeakerOn",
            SpatialMode.HeSuVi => "IconHeadset",
            _ => "IconSpeakerOff",
        };

        return Application.Current?.FindResource(key) as Geometry;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class BoolToStatusToneConverter : IValueConverter
{
    public StatusPillTone TrueTone { get; set; } = StatusPillTone.Success;
    public StatusPillTone FalseTone { get; set; } = StatusPillTone.Warning;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? TrueTone : FalseTone;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}

public sealed class PrerequisiteStatusToneToPillToneConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            PrerequisiteStatusTone.Ready => StatusPillTone.Success,
            PrerequisiteStatusTone.Optional => StatusPillTone.Muted,
            PrerequisiteStatusTone.Warning => StatusPillTone.Warning,
            _ => StatusPillTone.Muted,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        BindingOperations.DoNothing;
}
