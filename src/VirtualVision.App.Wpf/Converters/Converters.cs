using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VirtualVision.Abstractions;

namespace VirtualVision.Converters;

/// <summary>Converts between an enum value and "is this the parameter's value", for radio buttons.</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter?.ToString();

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string text ? Enum.Parse(targetType, text) : Binding.DoNothing;
}

/// <summary>Shows content only when the value is not null, or the reverse with the parameter "invert".</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is not null;
        return (parameter as string == "invert" ? !visible : visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Shows content only when the value is true, or the reverse with the parameter "invert".</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is true;
        return (parameter as string == "invert" ? !visible : visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Colors a log line by severity.</summary>
public sealed class SeverityToBrushConverter : IValueConverter
{
    private static readonly Brush Normal = Frozen(Color.FromRgb(45, 52, 62));
    private static readonly Brush Warning = Frozen(Color.FromRgb(166, 104, 0));
    private static readonly Brush Failure = Frozen(Color.FromRgb(190, 40, 40));

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        SimEventSeverity.Warning => Warning,
        SimEventSeverity.Error => Failure,
        _ => Normal,
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>Colors a device's lamp by health.</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DeviceHealth.Running => Brushes.MediumSeaGreen,
        DeviceHealth.Alarm => Brushes.OrangeRed,
        DeviceHealth.Faulted => Brushes.Crimson,
        _ => Brushes.LightGray,
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Shows a health value in Korean.</summary>
public sealed class HealthToTextConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DeviceHealth.Running => "동작 중",
        DeviceHealth.Alarm => "알람",
        DeviceHealth.Faulted => "모델 오류",
        _ => "정지",
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
