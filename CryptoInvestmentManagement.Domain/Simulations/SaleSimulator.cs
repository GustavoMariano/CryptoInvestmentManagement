using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Simulations;

public sealed record SaleOutcome(decimal SoldQuantity, decimal SoldPercentage, decimal ProceedsUsd, decimal SoldCostUsd,
    decimal RealizedProfitUsd, decimal? RealizedReturnPercentage, decimal RemainingQuantity, decimal RemainingCostUsd,
    decimal RemainingValueUsd, decimal RemainingProfitUsd, decimal? RemainingReturnPercentage, decimal? RemainingAverageUsd);

public static class SaleSimulator
{
    public static SimulationResult<SaleOutcome> ByQuantity(PositionAmounts position, decimal salePriceUsd, decimal soldQuantity)
    {
        if (!position.IsPositive)
            return position.Invalid<SaleOutcome>();
        if (salePriceUsd <= 0m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(salePriceUsd), "Sale price must be greater than zero.");
        if (soldQuantity < 0m || soldQuantity > position.Quantity)
            return SimulationResult<SaleOutcome>.Invalid(nameof(soldQuantity), "Quantity to sell must be between zero and the available quantity.");

        return Calculate(position, salePriceUsd, soldQuantity);
    }

    public static SimulationResult<SaleOutcome> ByPercentage(PositionAmounts position, decimal salePriceUsd, decimal soldPercentage)
    {
        if (!position.IsPositive)
            return position.Invalid<SaleOutcome>();
        if (salePriceUsd <= 0m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(salePriceUsd), "Sale price must be greater than zero.");
        if (soldPercentage is < 0m or > 100m)
            return SimulationResult<SaleOutcome>.Invalid(nameof(soldPercentage), "Percentage to sell must be between zero and 100.");

        var sold = DecimalPrecision.MultiplyDivide(position.Quantity, soldPercentage, 100m);
        if (sold is not decimal quantity || (soldPercentage < 100m && quantity == position.Quantity))
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        return Calculate(position, salePriceUsd, quantity, soldPercentage);
    }

    private static SimulationResult<SaleOutcome> Calculate(PositionAmounts position, decimal price, decimal sold,
        decimal? requestedPercentage = null)
    {
        if (position.AverageUsd is not decimal average)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        var remaining = position.Quantity - sold;
        if (sold > 0m && remaining == position.Quantity)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        // Compute the smaller leg directly so subtraction never erases its proportional cost.
        var soldIsSmaller = sold <= remaining;
        var smallerQuantity = soldIsSmaller ? sold : remaining;
        var smallerCost = requestedPercentage is decimal requestedPercent
            ? DecimalPrecision.ProductAtPercentage(position.InvestedUsd, 1m, requestedPercent, remaining: !soldIsSmaller)
            : DecimalPrecision.MultiplyDivide(position.InvestedUsd, smallerQuantity, position.Quantity);
        if (smallerCost is not decimal cost || (smallerQuantity > 0m && cost == position.InvestedUsd))
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        var otherCost = position.InvestedUsd - cost;
        if (cost > 0m && otherCost == position.InvestedUsd)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

        var soldCost = soldIsSmaller ? cost : otherCost;
        var remainingCost = soldIsSmaller ? otherCost : cost;
        // In percentage mode the requested fraction remains exact even if the displayed quantity had to be rounded.
        var proceeds = requestedPercentage is decimal fraction
            ? DecimalPrecision.ProductAtPercentage(position.Quantity, price, fraction, remaining: false)
            : Value(sold, price);
        var remainingValue = requestedPercentage is decimal rate
            ? DecimalPrecision.ProductAtPercentage(position.Quantity, price, rate, remaining: true)
            : Value(remaining, price);
        var soldPercentage = requestedPercentage ?? FinancialArithmetic.Percentage(sold, position.Quantity);
        if (proceeds is not decimal received || remainingValue is not decimal retained ||
            soldPercentage is not decimal percentage)
            return SimulationResult<SaleOutcome>.PrecisionLimit();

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
