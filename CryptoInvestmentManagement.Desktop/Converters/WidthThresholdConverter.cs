using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CryptoInvestmentManagement.Desktop.Converters;

public sealed class WidthThresholdConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width && parameter is string threshold &&
        double.TryParse(threshold, NumberStyles.Number, CultureInfo.InvariantCulture, out var limit) && width < limit;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        DependencyProperty.UnsetValue;
}
