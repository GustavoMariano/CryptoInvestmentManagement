using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CryptoInvestmentManagement.Desktop.Localization;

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

    public static string Format(decimal? rawValue, PortfolioNumberKind kind, CultureInfo culture, bool fullPrecision = false)
    {
        if (rawValue is not decimal value)
            return "—";

        var places = DisplayPlaces(value, kind, fullPrecision);
        if (kind is PortfolioNumberKind.Usd or PortfolioNumberKind.UnitUsd)
        {
            var usd = (NumberFormatInfo)culture.NumberFormat.Clone();
            usd.CurrencySymbol = culture.Name.Equals("pt-BR", StringComparison.OrdinalIgnoreCase) ? "US$" : "$";
            usd.CurrencyDecimalDigits = places;
            return value.ToString("C", usd);
        }

        var numeric = value.ToString(places == 0 ? "#,0" : "#,0." + new string('#', places), culture);
        return kind == PortfolioNumberKind.Percent ? numeric + culture.NumberFormat.PercentSymbol : numeric;
    }

    private static int DisplayPlaces(decimal value, PortfolioNumberKind kind, bool fullPrecision)
    {
        var canonical = value.ToString("0.############################", CultureInfo.InvariantCulture);
        var decimalPoint = canonical.IndexOf('.');
        var actualPlaces = decimalPoint < 0 ? 0 : canonical.Length - decimalPoint - 1;
        var ordinaryPlaces = kind switch
        {
            PortfolioNumberKind.UnitUsd => 4,
            PortfolioNumberKind.Quantity => 8,
            _ => 2
        };
        var minimum = kind is PortfolioNumberKind.Usd or PortfolioNumberKind.UnitUsd ? 2 : 0;
        if (fullPrecision)
            return Math.Max(minimum, actualPlaces);

        if (value != 0 && decimal.Round(value, ordinaryPlaces) == 0 && actualPlaces > ordinaryPlaces)
        {
            var firstSignificantPlace = 1;
            while (canonical[decimalPoint + firstSignificantPlace] == '0')
                firstSignificantPlace++;
            return Math.Min(actualPlaces, firstSignificantPlace + 3);
        }
        return Math.Max(minimum, Math.Min(ordinaryPlaces, actualPlaces));
    }

    private sealed record FormatRequest(PortfolioNumberKind Kind, bool FullPrecision);
}
