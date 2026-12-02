using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Desktop.Converters;

public enum PortfolioNumberKind { Usd, UnitUsd, Quantity, Percent }

public sealed class PortfolioNumberConverter : IMultiValueConverter
{
    public static PortfolioNumberConverter Shared { get; } = new();

    public static MultiBinding CreateBinding(string valuePath, PortfolioNumberKind kind, bool fullPrecision = false)
    {
        var binding = new MultiBinding
        {
            Converter = Shared,
            ConverterParameter = new FormatRequest(kind, fullPrecision),
            Mode = BindingMode.OneWay
        };
        binding.Bindings.Add(new Binding(valuePath));
        binding.Bindings.Add(new Binding(nameof(LocalizationSource.Culture)) { Source = LocalizationSource.Shared });
        return binding;
    }

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var numberCulture = values.Length > 1 && values[1] is CultureInfo localized ? localized : culture;
        var request = parameter switch
        {
            FormatRequest explicitRequest => explicitRequest,
            PortfolioNumberKind kind => new FormatRequest(kind, false),
            _ => new FormatRequest(PortfolioNumberKind.Usd, false)
        };
        return Format(values.Length > 0 && values[0] is decimal number ? number : null,
            request.Kind, numberCulture, request.FullPrecision);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();

    public static string Format(decimal? rawValue, PortfolioNumberKind kind, CultureInfo culture, bool fullPrecision = false) =>
        FinancialNumber.Format(rawValue, (FinancialNumberKind)kind, culture, fullPrecision);

    private sealed record FormatRequest(PortfolioNumberKind Kind, bool FullPrecision);
}
