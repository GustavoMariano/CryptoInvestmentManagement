namespace CryptoInvestmentManagement.Domain.Finance;

internal static class FinancialArithmetic
{
    public static decimal? Sum(IEnumerable<decimal> amounts)
    {
        try { return amounts.Sum(); }
        catch (OverflowException) { return null; }
    }

    // A positive result smaller than the decimal range can round to zero.
    public static decimal? DividePositive(decimal dividend, decimal divisor)
    {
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
                : amount / basis * 100m;

            return result == 0m && amount != 0m ? null : result;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
