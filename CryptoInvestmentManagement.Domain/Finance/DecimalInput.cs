using System.Globalization;

namespace CryptoInvestmentManagement.Domain.Finance;

public static class DecimalInput
{
    public static bool TryParseUser(string? text, out decimal value)
    {
        value = 0m;
        var input = text.AsSpan().Trim();
        if (input.IsEmpty)
            return false;

        var signLength = input[0] is '+' or '-' ? 1 : 0;
        var number = input[signLength..];
        var first = number.IndexOfAny('.', ',');
        if (first < 0)
            return IsDigits(number) && TryParse(input.ToString(), CultureInfo.InvariantCulture, out value);

        var last = number.LastIndexOfAny('.', ',');
        var decimalSeparator = number[last];
        var groupingSeparator = decimalSeparator == '.' ? ',' : '.';
        var groupedInteger = first != last && !number.Contains(groupingSeparator);
        if (groupedInteger)
            return IsGrouped(number, decimalSeparator) &&
                TryParse(input.ToString().Replace(decimalSeparator.ToString(), ""), CultureInfo.InvariantCulture, out value);

        var whole = number[..last];
        var fraction = number[(last + 1)..];
        if (!IsDigits(fraction))
            return false;

        string integral;
        if (first == last)
        {
            if (!whole.IsEmpty && !IsDigits(whole))
                return false;
            integral = whole.ToString();
        }
        else
        {
            if (!IsGrouped(whole, groupingSeparator))
                return false;
            integral = whole.ToString().Replace(groupingSeparator.ToString(), "");
        }

        var invariant = string.Concat(input[..signLength], integral.AsSpan(), ".".AsSpan(), fraction);
        return TryParse(invariant, CultureInfo.InvariantCulture, out value);
    }

    public static string NormalizeUser(string text, CultureInfo culture) =>
        TryParseUser(text, out var value) ? Format(value, culture) : text;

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

    private static bool IsDigits(ReadOnlySpan<char> text) =>
        !text.IsEmpty && text.IndexOfAnyExceptInRange('0', '9') < 0;

    private static bool IsGrouped(ReadOnlySpan<char> text, char separator)
    {
        var first = text.IndexOf(separator);
        if (first is < 1 or > 3 || !IsDigits(text[..first]))
            return false;

        for (var remaining = text[(first + 1)..]; ; remaining = remaining[4..])
        {
            if (remaining.Length < 3 || !IsDigits(remaining[..3]))
                return false;
            if (remaining.Length == 3)
                return true;
            if (remaining[3] != separator)
                return false;
        }
    }

    private static (string Whole, string Fraction) SplitDigits(ReadOnlySpan<char> text, string separator)
    {
        var index = text.IndexOf(separator, StringComparison.Ordinal);
        return index < 0
            ? (text.TrimStart('0').ToString(), "")
            : (text[..index].TrimStart('0').ToString(), text[(index + separator.Length)..].TrimEnd('0').ToString());
    }
}
