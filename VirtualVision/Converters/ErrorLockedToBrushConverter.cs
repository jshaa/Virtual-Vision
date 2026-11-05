using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VirtualVision.Converters
{
    public sealed class ErrorLockedToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return (value is bool && (bool)value) ? Brushes.OrangeRed : Brushes.LightGray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
