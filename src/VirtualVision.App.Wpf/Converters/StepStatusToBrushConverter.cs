using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using VirtualVision.Core.Sequence;

namespace VirtualVision.Converters
{
    public sealed class StepStatusToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is StepStatus)
            {
                switch ((StepStatus)value)
                {
                    case StepStatus.Pending:
                        return Brushes.LightGray;
                    case StepStatus.InProgress:
                        return Brushes.Gold;
                    case StepStatus.Complete:
                        return Brushes.MediumSeaGreen;
                    case StepStatus.NG:
                        return Brushes.OrangeRed;
                }
            }

            return Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
