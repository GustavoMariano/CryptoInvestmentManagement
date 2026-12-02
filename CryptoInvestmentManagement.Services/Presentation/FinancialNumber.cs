using System.Globalization;

namespace CryptoInvestmentManagement.Services.Presentation;

public enum FinancialNumberKind { Usd, UnitUsd, Quantity, Percent }

public static class FinancialNumber
{
    public static string Format(decimal? rawValue, FinancialNumberKind kind, CultureInfo culture, bool fullPrecision = false, bool fixedConsolidated = false, string unavailable = "—")
    {
        if (rawValue is not decimal value)
            return unavailable;

        var places = fixedConsolidated && !fullPrecision && kind == FinancialNumberKind.Usd
            ? 2 : DisplayPlaces(value, kind, fullPrecision);
        if (kind is FinancialNumberKind.Usd or FinancialNumberKind.UnitUsd)
        {
            var usd = (NumberFormatInfo)culture.NumberFormat.Clone();
            usd.CurrencySymbol = culture.Name.Equals("pt-BR", StringComparison.OrdinalIgnoreCase) ? "US$" : "$";
            usd.CurrencyDecimalDigits = places;
            return value.ToString("C", usd);
        }

        var numeric = value.ToString(places == 0 ? "#,0" : "#,0." + new string('#', places), culture);
        return kind == FinancialNumberKind.Percent ? numeric + culture.NumberFormat.PercentSymbol : numeric;
    }

    private static int DisplayPlaces(decimal value, FinancialNumberKind kind, bool fullPrecision)
    {
        var canonical = value.ToString("0.############################", CultureInfo.InvariantCulture);
        var decimalPoint = canonical.IndexOf('.');
        var actualPlaces = decimalPoint < 0 ? 0 : canonical.Length - decimalPoint - 1;
        var ordinaryPlaces = kind switch
        {
            FinancialNumberKind.UnitUsd => 4,
            FinancialNumberKind.Quantity => 8,
            _ => 2
        };
        var minimum = kind is FinancialNumberKind.Usd or FinancialNumberKind.UnitUsd ? 2 : 0;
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
}
