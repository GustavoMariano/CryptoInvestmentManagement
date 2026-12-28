using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Import;

public static class InventoryArithmetic
{
    public static decimal? AddExact(decimal left, decimal right) =>
        DecimalPrecision.SubtractExact(left, -right);

    public static decimal? SumExact(IEnumerable<decimal> amounts) => DecimalPrecision.Sum(amounts, requireExact: true);

    public static decimal? Value(decimal quantity, decimal unitPrice) =>
        FinancialArithmetic.MultiplyPositive(quantity, unitPrice);

    public static decimal? AddCapital(decimal left, decimal right) => DecimalPrecision.Sum([left, right]);

    public static decimal? EstimateResidualCapital(decimal quantity, decimal unpriced, decimal knownCapital)
    {
        if (quantity <= 0m || unpriced <= 0m || knownCapital <= 0m ||
            DecimalPrecision.CompareAverageToTarget(quantity, unpriced, 0.001m) > 0)
            return null;
        if (DecimalPrecision.MultiplyDivideByDifference(knownCapital, unpriced, quantity, unpriced) is not (> 0m and <= 1m))
            return null;
        return DecimalPrecision.MultiplyDivideByDifference(knownCapital, quantity, quantity, unpriced);
    }

    public static decimal? RemainingCapital(decimal capital, decimal before, decimal remaining, bool roundCapital = false)
    {
        if (capital < 0m || before <= 0m || remaining < 0m || remaining > before)
            return null;
        if (remaining == 0m || capital == 0m)
            return 0m;
        if (remaining == before)
            return capital;
        var result = DecimalPrecision.MultiplyDivide(capital, remaining, before);
        // Both parts of a positive basis must be representable after a partial debit.
        return result is > 0m && result < capital &&
            (roundCapital ? AddCapital(capital, -result.Value) : AddExact(capital, -result.Value)) is > 0m ? result : null;
    }

    public static decimal? Proportion(decimal value, decimal part, decimal total) =>
        value >= 0m && total > 0m && part >= 0m && part <= total ? DecimalPrecision.MultiplyDivide(value, part, total) : null;

    public static decimal? Average(decimal capital, decimal quantity) =>
        quantity > 0m && capital == 0m ? 0m : FinancialArithmetic.DividePositive(capital, quantity);
}
