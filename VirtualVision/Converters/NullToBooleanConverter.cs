using System;
using System.Globalization;
using System.Windows.Data;

namespace VirtualVision.Converters
{
    /// <summary>True when the bound value is non-null - used to enable/disable a panel bound to a "selected item" that may be null.</summary>
    public sealed class NullToBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value != null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
