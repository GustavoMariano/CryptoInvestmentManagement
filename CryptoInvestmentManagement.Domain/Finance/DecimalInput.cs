using System.Globalization;

namespace CryptoInvestmentManagement.Domain.Finance;

public static class DecimalInput
{
    public static bool TryParse(string? text, CultureInfo culture, out decimal value)
    {
        value = 0m;
        var input = text.AsSpan().Trim();
        var format = culture.NumberFormat;
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

        if (!decimal.TryParse(input, styles, format, out var parsed))
            return false;

        if (input.StartsWith(format.NegativeSign, StringComparison.Ordinal))
            input = input[format.NegativeSign.Length..];
        else if (input.StartsWith(format.PositiveSign, StringComparison.Ordinal))
            input = input[format.PositiveSign.Length..];

        // TryParse can silently round an over-precise input. Compare its digits before accepting it.
        var digits = SplitDigits(input, format.NumberDecimalSeparator);
        var canonical = Format(Math.Abs(parsed), culture);
        var parsedDigits = SplitDigits(canonical, format.NumberDecimalSeparator);
        if (digits != parsedDigits)
            return false;

        value = parsed;
        return true;
    }

    public static string Format(decimal value, CultureInfo culture) =>
        value.ToString("0.############################", culture);

    private static (string Whole, string Fraction) SplitDigits(ReadOnlySpan<char> text, string separator)
    {
        var index = text.IndexOf(separator, StringComparison.Ordinal);
        return index < 0
            ? (text.TrimStart('0').ToString(), "")
            : (text[..index].TrimStart('0').ToString(), text[(index + separator.Length)..].TrimEnd('0').ToString());
    }
}
