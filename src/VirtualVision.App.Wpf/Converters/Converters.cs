using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VirtualVision.Abstractions;
using VirtualVision.ViewModels;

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

/// <summary>
/// Colors a device's status: green for 정상적으로 작동, red for 비정상 작동, gray for 작동안함. Takes a
/// <see cref="DeviceStatusKind"/> or a <see cref="DeviceHealth"/>.
/// </summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    private static readonly Brush Working = Brush(DeviceStatusKind.Working);
    private static readonly Brush Abnormal = Brush(DeviceStatusKind.Abnormal);
    private static readonly Brush NotWorking = Brush(DeviceStatusKind.NotWorking);

    /// <summary>The brush for a state, shared and frozen.</summary>
    /// <param name="kind">The state.</param>
    /// <returns>The brush.</returns>
    public static Brush For(DeviceStatusKind kind) => kind switch
    {
        DeviceStatusKind.Working => Working,
        DeviceStatusKind.Abnormal => Abnormal,
        _ => NotWorking,
    };

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DeviceStatusKind kind => For(kind),
        DeviceHealth health => For(DeviceStatus.From(health)),
        _ => NotWorking,
    };

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();

    private static SolidColorBrush Brush(DeviceStatusKind kind)
    {
        var (r, g, b) = DeviceStatus.Rgb(kind);
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
