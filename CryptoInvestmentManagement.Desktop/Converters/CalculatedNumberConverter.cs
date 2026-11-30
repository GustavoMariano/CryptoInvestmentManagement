using System.Globalization;
using System.Windows.Data;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Desktop.Converters;

public sealed class CalculatedNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string text && parameter is PortfolioNumberKind kind && DecimalInput.TryParse(text, culture, out var number)
            ? PortfolioNumberConverter.Format(number, kind, culture) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
