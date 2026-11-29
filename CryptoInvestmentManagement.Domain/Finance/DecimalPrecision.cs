using System.Numerics;

namespace CryptoInvestmentManagement.Domain.Finance;

// Combines scaled decimal operands before rounding once at the available decimal precision.
internal static class DecimalPrecision
{
    private const int MaxScale = 28;
    private static readonly BigInteger Unit = BigInteger.Pow(10, MaxScale);
    private static readonly BigInteger MaxCoefficient = new(decimal.MaxValue);

    internal static decimal? MultiplyDivide(decimal amount, decimal multiplier, decimal divisor) =>
        Round(Units(amount) * Units(multiplier), Units(divisor) * Unit);

    internal static decimal? ApplyPercentage(decimal amount, decimal change) =>
        Round(Units(amount) * (100 * Unit + Units(change)), 100 * Unit * Unit);

    internal static decimal? ProductAtPercentage(decimal quantity, decimal price, decimal percent, bool remaining)
    {
        var percentage = Units(percent);
        return Round(Units(quantity) * Units(price) * (remaining ? 100 * Unit - percentage : percentage),
            100 * Unit * Unit * Unit);
    }

    internal static decimal? PurchaseAverage(decimal quantity, decimal capital, decimal price, decimal contribution) =>
        Round((Units(capital) + Units(contribution)) * Units(price),
            Units(quantity) * Units(price) + Units(contribution) * Unit);

    internal static decimal? ContributionForAverage(decimal quantity, decimal capital, decimal price, decimal target) =>
        Round((Units(capital) * Unit - Units(target) * Units(quantity)) * Units(price),
            (Units(target) - Units(price)) * Unit * Unit);

    internal static int CompareAverageToTarget(decimal quantity, decimal capital, decimal target) =>
        (Units(capital) * Unit).CompareTo(Units(quantity) * Units(target));

    internal static bool WithinOneRoundingUnit(decimal actual, decimal expected)
    {
        var magnitude = BigInteger.Max(BigInteger.Abs(Units(actual)), BigInteger.Abs(Units(expected)));
        var step = BigInteger.One;
        while (magnitude > MaxCoefficient * step)
            step *= 10;

        return BigInteger.Abs(Units(actual) - Units(expected)) <= step;
    }

    private static BigInteger Units(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var coefficient = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        var scale = (bits[3] >> 16) & 0xFF;
        return (bits[3] < 0 ? -coefficient : coefficient) * BigInteger.Pow(10, MaxScale - scale);
    }

    private static decimal? Round(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero)
            return null;
        if (numerator.IsZero)
            return 0m;

        var negative = numerator.Sign != denominator.Sign;
        numerator = BigInteger.Abs(numerator);
        denominator = BigInteger.Abs(denominator);
        if (numerator > MaxCoefficient * denominator)
            return null;

        var scaled = numerator * Unit;
        for (var scale = MaxScale; scale >= 0; scale--, scaled /= 10)
        {
            var coefficient = BigInteger.DivRem(scaled, denominator, out var remainder);
            var midpoint = (remainder * 2).CompareTo(denominator);
            if (midpoint > 0 || (midpoint == 0 && !coefficient.IsEven))
                coefficient++;
            if (coefficient > MaxCoefficient)
                continue;
            if (coefficient.IsZero)
                return null;

            return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
                unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
                unchecked((int)(uint)(coefficient >> 64)), negative, (byte)scale);
        }

        return null;
    }
}
