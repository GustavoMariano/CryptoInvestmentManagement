using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Simulations;

public sealed record SaleOutcome(decimal SoldQuantity, decimal SoldPercentage, decimal ProceedsUsd, decimal? SoldCostUsd,
    decimal? RealizedProfitUsd, decimal? RealizedReturnPercentage, decimal RemainingQuantity, decimal? RemainingCostUsd,
    decimal RemainingValueUsd, decimal? RemainingProfitUsd, decimal? RemainingReturnPercentage, decimal? RemainingAverageUsd);

public static class SaleSimulator
{
    public static SimulationResult<SaleOutcome> ByQuantity(PositionAmounts position, decimal salePriceUsd, decimal soldQuantity)
    {
        if (!position.CanValue)
            return position.Invalid<SaleOutcome>();
        if (salePriceUsd <= 0m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(salePriceUsd), "Sale price must be greater than zero.");
        if (soldQuantity < 0m || soldQuantity > position.Quantity)
            return SimulationResult<SaleOutcome>.Invalid(nameof(soldQuantity), "Quantity to sell must be between zero and the available quantity.");

        return Calculate(position, salePriceUsd, soldQuantity);
    }

    public static SimulationResult<SaleOutcome> ByPercentage(PositionAmounts position, decimal salePriceUsd, decimal soldPercentage)
    {
        if (!position.CanValue)
            return position.Invalid<SaleOutcome>();
        if (salePriceUsd <= 0m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(salePriceUsd), "Sale price must be greater than zero.");
        if (soldPercentage is < 0m or > 100m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(soldPercentage), "Percentage to sell must be between zero and 100.");

        var sold = DecimalPrecision.MultiplyDivideExact(position.Quantity, soldPercentage, 100m);
        if (sold is not decimal quantity)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        return Calculate(position, salePriceUsd, quantity, soldPercentage);
    }

    private static SimulationResult<SaleOutcome> Calculate(PositionAmounts position, decimal price, decimal sold,
        decimal? requestedPercentage = null)
    {
        if (DecimalPrecision.SubtractExact(position.Quantity, sold) is not decimal remaining)
            return SimulationResult<SaleOutcome>.PrecisionLimit();
        var soldPercentage = requestedPercentage ?? FinancialArithmetic.Percentage(sold, position.Quantity);
        if (Value(sold, price) is not decimal received || Value(remaining, price) is not decimal retained ||
            soldPercentage is not decimal percentage)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        if (position.InvestedUsd is not decimal capital)
            return SimulationResult<SaleOutcome>.Valid(new(sold, percentage, received, sold == 0m ? 0m : null,
                sold == 0m ? 0m : null, null, remaining, remaining == 0m ? 0m : null, retained,
                remaining == 0m ? 0m : null, null, null));
        if (position.AverageUsd is not decimal average)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        // Compute the smaller leg directly so subtraction never erases its proportional cost.
        var soldIsSmaller = sold <= remaining;
        var smallerQuantity = soldIsSmaller ? sold : remaining;
        var smallerCost = DecimalPrecision.MultiplyDivide(capital, smallerQuantity, position.Quantity);
        var largerCost = smallerCost is decimal rounded ? DecimalPrecision.SubtractExact(capital, rounded) : null;
        if (smallerCost.HasValue && !largerCost.HasValue)
        {
            // A repeating cost may need the coarser precision of the larger leg so both amounts add up exactly.
            largerCost = DecimalPrecision.MultiplyDivide(capital, Math.Max(sold, remaining), position.Quantity);
            smallerCost = largerCost is decimal larger ? DecimalPrecision.SubtractExact(capital, larger) : null;
        }
        if (smallerCost is not decimal cost || largerCost is not decimal otherCost ||
            (smallerQuantity > 0m && (cost <= 0m || otherCost <= 0m)))
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        var soldCost = soldIsSmaller ? cost : otherCost;
        var remainingCost = soldIsSmaller ? otherCost : cost;
        var realizedProfit = received - soldCost;
        var remainingProfit = retained - remainingCost;
        var realizedReturn = FinancialArithmetic.Percentage(realizedProfit, soldCost);
        var remainingReturn = FinancialArithmetic.Percentage(remainingProfit, remainingCost);
        if ((soldCost > 0m && realizedReturn is null) || (remainingCost > 0m && remainingReturn is null))
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        return SimulationResult<SaleOutcome>.Valid(new(sold, percentage, received, soldCost, realizedProfit, realizedReturn,
            remaining, remainingCost, retained, remainingProfit, remainingReturn, remaining == 0m ? null : average));
    }

    private static decimal? Value(decimal quantity, decimal price) =>
        quantity == 0m ? 0m : FinancialArithmetic.MultiplyPositive(quantity, price);
}
