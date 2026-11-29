namespace CryptoInvestmentManagement.Domain.Finance;

internal static class FinancialArithmetic
{
    public static decimal? Sum(IEnumerable<decimal> amounts) => DecimalPrecision.Sum(amounts);

    // A positive result smaller than the decimal range can round to zero.
    public static decimal? DividePositive(decimal dividend, decimal divisor)
    {
        if (dividend <= 0m || divisor <= 0m)
            return null;
        try
        {
            var result = dividend / divisor;
            return result > 0m ? result : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public static decimal? MultiplyPositive(decimal left, decimal right)
    {
        try
        {
            var result = left * right;
            return result > 0m ? result : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    public static decimal? Percentage(decimal? numerator, decimal? denominator)
    {
        if (numerator is not decimal amount || denominator is not decimal basis || basis <= 0m)
            return null;

        try
        {
            // Scale first when possible to preserve small percentages without overflowing large ones.
            var result = Math.Abs(amount) <= decimal.MaxValue / 100m
                ? amount * 100m / basis
                : DecimalPrecision.MultiplyDivide(amount, 100m, basis);

            return result == 0m && amount != 0m ? null : result;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
