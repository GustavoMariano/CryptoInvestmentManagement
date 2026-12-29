using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;

namespace CryptoInvestmentManagement.Domain.Simulations;

public sealed record FutureValueOutcome(
    decimal? AveragePriceUsd, decimal? InvestedUsd, decimal FuturePriceUsd, decimal FutureValueUsd,
    decimal? ProjectedProfitUsd, decimal? ProjectedReturnPercentage, decimal? ReferenceValueUsd,
    decimal? ValueChangeUsd, decimal? ValueChangePercentage)
{
    public decimal? BreakEvenPriceUsd => AveragePriceUsd;
}

public sealed record ProfitTargetOutcome(decimal RequiredPriceUsd, decimal RequiredValueUsd, decimal DesiredProfitUsd,
    decimal DesiredReturnPercentage, decimal AveragePriceUsd);

public enum BreakEvenRelation { Below, At, Above }

public sealed record BreakEvenOutcome(decimal BreakEvenPriceUsd, decimal? ReferencePriceUsd, decimal? RequiredChangeUsd,
    decimal? RequiredChangePercentage, BreakEvenRelation? ReferenceRelation);

public static class PositionSimulator
{
    public static SimulationResult<FutureValueOutcome> FutureValue(PositionAmounts position, decimal futurePriceUsd,
        decimal? referencePriceUsd = null)
    {
        if (!position.CanValue)
            return position.Invalid<FutureValueOutcome>();
        if (futurePriceUsd < 0m)
            return SimulationResult<FutureValueOutcome>.Invalid(nameof(futurePriceUsd), "Future price must be nonnegative.");
        if (referencePriceUsd is <= 0m)
            return SimulationResult<FutureValueOutcome>.Invalid(nameof(referencePriceUsd), "Reference price must be greater than zero.");

        var projected = PortfolioCalculator.ValueScenario(0, null, position.Quantity, position.InvestedUsd, futurePriceUsd);
        if (projected.CurrentValue is not decimal value || (position.InvestedUsd.HasValue &&
            (projected.AveragePurchaseValue is null || projected.UnrealizedProfit is null || projected.ReturnPercentage is null)))
            return SimulationResult<FutureValueOutcome>.PrecisionLimit();

        var reference = referencePriceUsd is decimal price
            ? FinancialArithmetic.MultiplyPositive(position.Quantity, price) : null;
        var change = value - reference;
        var changePercentage = FinancialArithmetic.Percentage(change, reference);
        if (referencePriceUsd.HasValue && changePercentage is null)
            return SimulationResult<FutureValueOutcome>.PrecisionLimit();

        return SimulationResult<FutureValueOutcome>.Valid(new(projected.AveragePurchaseValue, position.InvestedUsd,
            futurePriceUsd, value, projected.UnrealizedProfit, projected.ReturnPercentage, reference, change, changePercentage));
    }

    public static SimulationResult<ProfitTargetOutcome> QuoteForProfit(PositionAmounts position, decimal desiredProfitUsd)
    {
        if (!position.IsPositive)
            return position.Invalid<ProfitTargetOutcome>();
        if (desiredProfitUsd < 0m)
            return SimulationResult<ProfitTargetOutcome>.Invalid(nameof(desiredProfitUsd), "Desired profit must be nonnegative.");

        return CompleteTarget(position, desiredProfitUsd,
            FinancialArithmetic.Percentage(desiredProfitUsd, position.InvestedUsd));
    }

    public static SimulationResult<ProfitTargetOutcome> QuoteForReturn(PositionAmounts position, decimal desiredReturnPercentage)
    {
        if (!position.IsPositive)
            return position.Invalid<ProfitTargetOutcome>();
        if (desiredReturnPercentage < 0m)
            return SimulationResult<ProfitTargetOutcome>.Invalid(nameof(desiredReturnPercentage), "Desired return must be nonnegative.");

        return CompleteTarget(position, DecimalPrecision.MultiplyDivide(position.InvestedUsd!.Value, desiredReturnPercentage, 100m),
            desiredReturnPercentage);
    }

    public static SimulationResult<BreakEvenOutcome> BreakEven(PositionAmounts position, decimal? referencePriceUsd = null)
    {
        if (!position.IsPositive)
            return position.Invalid<BreakEvenOutcome>();
        if (referencePriceUsd is <= 0m)
            return SimulationResult<BreakEvenOutcome>.Invalid(nameof(referencePriceUsd), "Reference price must be greater than zero.");
        if (position.AverageUsd is not decimal average)
            return SimulationResult<BreakEvenOutcome>.PrecisionLimit();
        if (referencePriceUsd is not decimal reference)
            return SimulationResult<BreakEvenOutcome>.Valid(new(average, null, null, null, null));

        var change = average - reference;
        var percentage = FinancialArithmetic.Percentage(change, reference);
        if (percentage is null)
            return SimulationResult<BreakEvenOutcome>.PrecisionLimit();

        var relation = change > 0m ? BreakEvenRelation.Below : change < 0m ? BreakEvenRelation.Above : BreakEvenRelation.At;
        return SimulationResult<BreakEvenOutcome>.Valid(new(average, reference, change, percentage, relation));
    }

    private static SimulationResult<ProfitTargetOutcome> CompleteTarget(PositionAmounts position, decimal? profit, decimal? percent)
    {
        if (profit is not decimal desiredProfit || percent is not decimal desiredReturn || position.AverageUsd is not decimal average)
            return SimulationResult<ProfitTargetOutcome>.PrecisionLimit();

        try
        {
            var value = position.InvestedUsd!.Value + desiredProfit;
            var price = FinancialArithmetic.DividePositive(value, position.Quantity);
            if (price is null || (desiredProfit > 0m && (value == position.InvestedUsd || price == average)))
                return SimulationResult<ProfitTargetOutcome>.PrecisionLimit();

            return SimulationResult<ProfitTargetOutcome>.Valid(new(price.Value, value, desiredProfit, desiredReturn, average));
        }
        catch (OverflowException)
        {
            return SimulationResult<ProfitTargetOutcome>.PrecisionLimit();
        }
    }
}
