using System.Numerics;

namespace CryptoInvestmentManagement.Domain.Finance;

// Combines scaled decimal operands before rounding once at the available decimal precision.
internal static class DecimalPrecision
{
    private const int MaxScale = 28;
    private static readonly BigInteger[] PowersOfTen = Enumerable.Range(0, MaxScale + 1)
        .Select(scale => BigInteger.Pow(10, scale)).ToArray();
    private static readonly BigInteger Unit = PowersOfTen[MaxScale];
    private static readonly BigInteger MaxCoefficient = new(decimal.MaxValue);

    internal static decimal? MultiplyDivide(decimal amount, decimal multiplier, decimal divisor) =>
        Round(Units(amount) * Units(multiplier), Units(divisor) * Unit);

    internal static decimal? MultiplyDivideByDifference(decimal amount, decimal multiplier, decimal total, decimal part) =>
        Round(Units(amount) * Units(multiplier), (Units(total) - Units(part)) * Unit);

    internal static decimal? ApplyPercentage(decimal amount, decimal change) =>
        Round(Units(amount) * (100 * Unit + Units(change)), 100 * Unit * Unit);

    internal static decimal? MultiplyDivideExact(decimal amount, decimal multiplier, decimal divisor) =>
        Exact(Units(amount) * Units(multiplier), Units(divisor) * Unit);

    internal static decimal? SubtractExact(decimal left, decimal right) =>
        Exact(Units(left) - Units(right), Unit);

    internal static decimal? Sum(IEnumerable<decimal> amounts, bool requireExact = false)
    {
        var total = BigInteger.Zero;
        foreach (var amount in amounts)
            total += Units(amount);
        return requireExact ? Exact(total, Unit) : Round(total, Unit);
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
        var actualUnits = Units(actual);
        var expectedUnits = Units(expected);
        var magnitude = BigInteger.Max(BigInteger.Abs(actualUnits), BigInteger.Abs(expectedUnits));
        var step = BigInteger.One;
        while (magnitude > MaxCoefficient * step)
            step *= 10;

        return BigInteger.Abs(actualUnits - expectedUnits) <= step;
    }

    private static decimal? Exact(BigInteger numerator, BigInteger denominator) =>
        Round(numerator, denominator) is decimal result && Units(result) * denominator == numerator * Unit
            ? result : null;

    private static BigInteger Units(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var coefficient = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        var scale = (bits[3] >> 16) & 0xFF;
        return (bits[3] < 0 ? -coefficient : coefficient) * PowersOfTen[MaxScale - scale];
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
        var ceiling = MaxCoefficient * denominator;
        if (numerator > ceiling)
            return null;

        var scale = MaxScale;
        var scaled = numerator * Unit;
        while (scaled > ceiling)
        {
            scaled /= 10;
            scale--;
        }

        var coefficient = BigInteger.DivRem(scaled, denominator, out var remainder);
        var midpoint = (remainder * 2).CompareTo(denominator);
        var roundUp = midpoint > 0 || (midpoint == 0 && !coefficient.IsEven);
        if (roundUp)
            coefficient++;

        // The finest skipped scale has a last value which can be closer than the coarser grid.
        var coarserError = roundUp ? denominator - remainder : remainder;
        if (scale < MaxScale && scaled * 10 - ceiling < coarserError * 10)
        {
            coefficient = MaxCoefficient;
            scale++;
        }

        return coefficient.IsZero ? null : new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(coefficient >> 64)), negative, (byte)scale);
    }
}
