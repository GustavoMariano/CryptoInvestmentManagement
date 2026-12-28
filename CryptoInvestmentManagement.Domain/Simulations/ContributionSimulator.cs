using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Simulations;

public sealed record ContributionOutcome(
    decimal? PreviousAverageUsd, decimal? NewAverageUsd, decimal AcquiredQuantity, decimal FinalQuantity,
    decimal? PreviousInvestedUsd, decimal? FinalInvestedUsd, decimal? AverageChangeUsd, decimal? AverageChangePercentage);

public sealed record TargetAverageOutcome(decimal TargetAverageUsd, decimal RequiredContributionUsd, ContributionOutcome Purchase);

public static class ContributionSimulator
{
    public static SimulationResult<ContributionOutcome> AfterPurchase(
        PositionAmounts position, decimal purchasePriceUsd, decimal contributionUsd)
    {
        if (purchasePriceUsd <= 0m)
            return SimulationResult<ContributionOutcome>.Invalid(nameof(purchasePriceUsd), "Purchase price must be greater than zero.");
        if (contributionUsd < 0m)
            return SimulationResult<ContributionOutcome>.Invalid(nameof(contributionUsd), "Contribution must be nonnegative.");

        var firstPurchase = position.Quantity == 0m && position.InvestedUsd is null or 0m;
        if (firstPurchase)
            position = new PositionAmounts(0m, 0m);
        if (position.Quantity > 0m && position.InvestedUsd is null)
        {
            var added = contributionUsd == 0m ? 0m : FinancialArithmetic.DividePositive(contributionUsd, purchasePriceUsd);
            var units = added is decimal change ? DecimalPrecision.Sum([position.Quantity, change], requireExact: true) : null;
            return units is decimal quantity && (contributionUsd == 0m || quantity > position.Quantity)
                ? SimulationResult<ContributionOutcome>.Valid(new(null, null, added!.Value, quantity, null, null, null, null))
                : SimulationResult<ContributionOutcome>.PrecisionLimit();
        }
        if (!firstPurchase && !position.IsPositive)
            return position.Invalid<ContributionOutcome>();
        if (firstPurchase && contributionUsd == 0m)
            return SimulationResult<ContributionOutcome>.Invalid(nameof(contributionUsd), "A first purchase needs a positive contribution.");

        var previousAverage = position.AverageUsd;
        if (!firstPurchase && previousAverage is null)
            return SimulationResult<ContributionOutcome>.PrecisionLimit();

        if (contributionUsd == 0m && previousAverage is decimal unchanged)
            return SimulationResult<ContributionOutcome>.Valid(new(
                unchanged, unchanged, 0m, position.Quantity, position.InvestedUsd, position.InvestedUsd, 0m, 0m));

        try
        {
            var acquired = FinancialArithmetic.DividePositive(contributionUsd, purchasePriceUsd);
            var finalQuantity = position.Quantity + acquired;
            var finalCapital = position.InvestedUsd!.Value + contributionUsd;
            var average = DecimalPrecision.PurchaseAverage(position.Quantity, position.InvestedUsd.Value, purchasePriceUsd, contributionUsd);
            if (acquired is not decimal acquiredQuantity || finalQuantity is not decimal quantity || average is not decimal price ||
                quantity == position.Quantity || finalCapital == position.InvestedUsd)
                return SimulationResult<ContributionOutcome>.PrecisionLimit();

            var averageChange = price - previousAverage;
            var percentage = FinancialArithmetic.Percentage(averageChange, previousAverage);
            if (!firstPurchase && percentage is null)
                return SimulationResult<ContributionOutcome>.PrecisionLimit();

            return SimulationResult<ContributionOutcome>.Valid(new(
                previousAverage, price, acquiredQuantity, quantity, position.InvestedUsd, finalCapital, averageChange, percentage));
        }
        catch (OverflowException)
        {
            return SimulationResult<ContributionOutcome>.PrecisionLimit();
        }
    }

    public static SimulationResult<TargetAverageOutcome> ForTargetAverage(
        PositionAmounts position, decimal purchasePriceUsd, decimal targetAverageUsd)
    {
        if (!position.IsPositive)
            return position.Invalid<TargetAverageOutcome>();
        if (purchasePriceUsd <= 0m)
            return SimulationResult<TargetAverageOutcome>.Invalid(nameof(purchasePriceUsd), "Purchase price must be greater than zero.");
        if (targetAverageUsd <= 0m)
            return SimulationResult<TargetAverageOutcome>.Invalid(nameof(targetAverageUsd), "Target average must be greater than zero.");
        var previousAverage = position.AverageUsd;

        decimal contributionUsd;
        if (targetAverageUsd == previousAverage)
        {
            contributionUsd = 0m;
        }
        else
        {
            if (targetAverageUsd == purchasePriceUsd)
                return SimulationResult<TargetAverageOutcome>.Impossible("No finite contribution can reach the purchase price exactly.");
            var currentSide = DecimalPrecision.CompareAverageToTarget(position.Quantity, position.InvestedUsd!.Value, targetAverageUsd);
            if (currentSide != targetAverageUsd.CompareTo(purchasePriceUsd))
                return SimulationResult<TargetAverageOutcome>.Impossible("The target must be strictly between the current average and the purchase price.");
            if (!previousAverage.HasValue)
                return SimulationResult<TargetAverageOutcome>.PrecisionLimit();

            var required = DecimalPrecision.ContributionForAverage(position.Quantity, position.InvestedUsd.Value, purchasePriceUsd, targetAverageUsd);
            if (required is not > 0m)
                return SimulationResult<TargetAverageOutcome>.PrecisionLimit();
            contributionUsd = required.Value;
        }

        var forward = AfterPurchase(position, purchasePriceUsd, contributionUsd);
        if (forward.Value is not { NewAverageUsd: decimal resultingAverage } purchase ||
            (contributionUsd > 0m && resultingAverage == previousAverage) ||
            !DecimalPrecision.WithinOneRoundingUnit(resultingAverage, targetAverageUsd))
            return SimulationResult<TargetAverageOutcome>.PrecisionLimit();

        return SimulationResult<TargetAverageOutcome>.Valid(new(targetAverageUsd, contributionUsd, purchase));
    }
}
