using CryptoInvestmentManagement.Domain.Simulations;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Simulations;

public sealed class ContributionSimulatorTests
{
    private static readonly PositionAmounts Bitcoin = new(0.05m, 4000m);
    private const decimal Smallest = 0.0000000000000000000000000001m;

    [Fact]
    public void PurchaseExampleKeepsFullQuantityPrecisionAndComputesTheNewAverage()
    {
        var result = ContributionSimulator.AfterPurchase(Bitcoin, 60000m, 1000m);
        Assert.Equal(SimulationStatus.Valid, result.Status);
        var value = Assert.IsType<ContributionOutcome>(result.Value);
        Assert.Equal(80000m, value.PreviousAverageUsd);
        Assert.Equal(75000m, value.NewAverageUsd);
        Assert.Equal(0.0166666666666666666666666667m, value.AcquiredQuantity);
        Assert.Equal(Bitcoin.Quantity + value.AcquiredQuantity, value.FinalQuantity);
        Assert.Equal(4000m, value.PreviousInvestedUsd);
        Assert.Equal(5000m, value.FinalInvestedUsd);
        Assert.Equal(-5000m, value.AverageChangeUsd);
        Assert.Equal(-6.25m, value.AverageChangePercentage);
    }

    [Theory]
    [InlineData(60000, -5)]
    [InlineData(80000, 0)]
    [InlineData(120000, 8)]
    public void AverageMovesTowardThePurchasePrice(int purchasePrice, int direction)
    {
        var value = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(Bitcoin, purchasePrice, 3000m).Value);
        Assert.InRange(value.NewAverageUsd!.Value, Math.Min(80000m, purchasePrice), Math.Max(80000m, purchasePrice));
        Assert.Equal(Math.Sign(direction), Math.Sign(value.NewAverageUsd!.Value - 80000m));
        Assert.Equal(Bitcoin.InvestedUsd + 3000m, value.FinalInvestedUsd);
        Assert.Equal(Bitcoin.Quantity + value.AcquiredQuantity, value.FinalQuantity);
    }

    [Fact]
    public void FirstPurchaseAndZeroContributionPreserveTheDifferenceBetweenZeroAndUnavailable()
    {
        var first = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(default, 3m, 1m).Value);
        Assert.Equal(0m, first.PreviousInvestedUsd);
        Assert.Null(first.PreviousAverageUsd);
        Assert.Null(first.AverageChangeUsd);
        Assert.Null(first.AverageChangePercentage);
        Assert.Equal(3m, first.NewAverageUsd);
        Assert.Equal(0.3333333333333333333333333333m, first.FinalQuantity);

        var unchanged = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(Bitcoin, 100000m, 0m).Value);
        Assert.Equal(0m, unchanged.AcquiredQuantity);
        Assert.Equal(Bitcoin.Quantity, unchanged.FinalQuantity);
        Assert.Equal(Bitcoin.InvestedUsd, unchanged.FinalInvestedUsd);
        Assert.Equal(80000m, unchanged.NewAverageUsd);
        Assert.Equal(0m, unchanged.AverageChangeUsd);
        Assert.Equal(0m, unchanged.AverageChangePercentage);
    }

    [Fact]
    public void ImportedUnknownCostAllowsAmountAndValueProjectionsOnly()
    {
        var position = new PositionAmounts(4m, null);
        var contribution = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(position, 2m, 6m).Value);
        Assert.Equal(7m, contribution.FinalQuantity);
        Assert.Null(contribution.NewAverageUsd);
        Assert.Null(contribution.FinalInvestedUsd);
        var value = Assert.IsType<FutureValueOutcome>(PositionSimulator.FutureValue(position, 5m, 2m).Value);
        Assert.Equal(20m, value.FutureValueUsd);
        Assert.Equal(12m, value.ValueChangeUsd);
        Assert.Null(value.ProjectedProfitUsd);
        var sale = Assert.IsType<SaleOutcome>(SaleSimulator.ByQuantity(position, 5m, 2m).Value);
        Assert.Equal(10m, sale.ProceedsUsd);
        Assert.Null(sale.RealizedProfitUsd);
        Assert.Null(sale.RemainingCostUsd);
        var portfolio = PortfolioSimulator.WithGeneralChange([new(7, "UNKNOWN", position, 5m)], 20m).Value!;
        Assert.Equal(24m, portfolio.Projected.ValueUsd);
        Assert.Null(portfolio.Projected.ProfitUsd);
        Assert.False(portfolio.Projected.HasPrecisionLimit);
        Assert.Equal(SimulationStatus.InvalidInput, PositionSimulator.BreakEven(position).Status);
    }

    [Theory]
    [InlineData(0, 0, 1, 0, "contributionUsd")]
    [InlineData(0, 1, 1, 1, "Quantity")]
    [InlineData(1, 0, 1, 1, "InvestedUsd")]
    [InlineData(-1, 1, 1, 1, "Quantity")]
    [InlineData(1, -1, 1, 1, "InvestedUsd")]
    [InlineData(1, 1, 0, 1, "purchasePriceUsd")]
    [InlineData(1, 1, -1, 1, "purchasePriceUsd")]
    [InlineData(1, 1, 1, -1, "contributionUsd")]
    public void RejectsInvalidPurchases(int quantity, int capital, int price, int contribution, string parameter)
    {
        var result = ContributionSimulator.AfterPurchase(new(quantity, capital), price, contribution);
        Assert.Equal(SimulationStatus.InvalidInput, result.Status);
        Assert.Equal(parameter, result.Parameter);
        Assert.Null(result.Value);
    }

    [Fact]
    public void PurchaseSupportsVerySmallPricesAndQuantitiesWithoutFixingAScale()
    {
        var tinyPrice = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(default, Smallest, 1m).Value);
        Assert.Equal(10000000000000000000000000000m, tinyPrice.AcquiredQuantity);
        Assert.Equal(Smallest, tinyPrice.NewAverageUsd);
        var tinyQuantity = Assert.IsType<ContributionOutcome>(ContributionSimulator.AfterPurchase(new(Smallest, Smallest), 1m, Smallest).Value);
        Assert.Equal(2m * Smallest, tinyQuantity.FinalQuantity);
        Assert.Equal(1m, tinyQuantity.NewAverageUsd);
    }

    [Fact]
    public void PurchaseReportsUnderflowOverflowAndAnIncrementLostAtDecimalPrecision()
    {
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.AfterPurchase(default, 3m, Smallest).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.AfterPurchase(default, Smallest, decimal.MaxValue).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.AfterPurchase(new(1m, decimal.MaxValue), 1m, 10m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.AfterPurchase(new(10m, 10m), 1m, Smallest).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.AfterPurchase(new(Smallest, decimal.MaxValue), 1m, 0m).Status);
    }

    [Fact]
    public void InverseExampleReachesTheTargetUsingTheForwardSimulator()
    {
        var result = ContributionSimulator.ForTargetAverage(Bitcoin, 60000m, 68000m);
        var value = Assert.IsType<TargetAverageOutcome>(result.Value);
        Assert.Equal(68000m, value.TargetAverageUsd);
        Assert.Equal(4500m, value.RequiredContributionUsd);
        Assert.Equal(0.075m, value.Purchase.AcquiredQuantity);
        Assert.Equal(0.125m, value.Purchase.FinalQuantity);
        Assert.Equal(8500m, value.Purchase.FinalInvestedUsd);
        Assert.Equal(68000m, value.Purchase.NewAverageUsd);
        Assert.Equal(ContributionSimulator.AfterPurchase(Bitcoin, 60000m, 4500m).Value, value.Purchase);
    }

    [Fact]
    public void AnUpwardTargetAndAnOrdinaryRepeatingContributionBothRoundTrip()
    {
        var next = Assert.IsType<TargetAverageOutcome>(ContributionSimulator.ForTargetAverage(Bitcoin, 120000m, 100000m).Value);
        Assert.Equal(6000m, next.RequiredContributionUsd);
        Assert.Equal(100000m, next.Purchase.NewAverageUsd);
        var recurring = Assert.IsType<TargetAverageOutcome>(ContributionSimulator.ForTargetAverage(new(1m, 4m), 1m, 2.8m).Value);
        Assert.Equal(0.6666666666666666666666666667m, recurring.RequiredContributionUsd);
        Assert.Equal(2.8m, recurring.Purchase.NewAverageUsd);
    }

    [Theory]
    [InlineData(60000)]
    [InlineData(80000)]
    [InlineData(120000)]
    public void ATargetEqualToTheCurrentAverageNeedsZeroContribution(int price)
    {
        var value = Assert.IsType<TargetAverageOutcome>(ContributionSimulator.ForTargetAverage(Bitcoin, price, 80000m).Value);
        Assert.Equal(0m, value.RequiredContributionUsd);
        Assert.Equal(80000m, value.Purchase.NewAverageUsd);
    }

    [Theory]
    [InlineData(60000, 60000)]
    [InlineData(60000, 59000)]
    [InlineData(60000, 81000)]
    [InlineData(80000, 68000)]
    [InlineData(120000, 120000)]
    [InlineData(120000, 130000)]
    [InlineData(120000, 70000)]
    public void CannotReachThePurchasePriceOrTargetsOutsideTheOpenInterval(int price, int target)
    {
        var result = ContributionSimulator.ForTargetAverage(Bitcoin, price, target);
        Assert.Equal(SimulationStatus.Impossible, result.Status);
        Assert.Null(result.Value);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Theory]
    [InlineData(0, 1, 1, 1, "Quantity")]
    [InlineData(1, 0, 1, 1, "InvestedUsd")]
    [InlineData(1, 1, 0, 1, "purchasePriceUsd")]
    [InlineData(1, 1, 1, -1, "targetAverageUsd")]
    public void InverseRejectsNonpositiveInputs(int quantity, int capital, int price, int target, string parameter)
    {
        var result = ContributionSimulator.ForTargetAverage(new(quantity, capital), price, target);
        Assert.Equal(SimulationStatus.InvalidInput, result.Status);
        Assert.Equal(parameter, result.Parameter);
    }

    [Fact]
    public void AFeasibleTargetCanExceedDecimalRangeAndIsDistinctFromAnImpossibleOne()
    {
        var result = ContributionSimulator.ForTargetAverage(Bitcoin, 60000m, 60000.000000000000000000000001m);
        Assert.Equal(SimulationStatus.PrecisionLimit, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void FeasibilityCanStillBeClassifiedWhenTheOriginalAverageDoesNotFitDecimal()
    {
        var position = new PositionAmounts(Smallest, decimal.MaxValue);
        Assert.Equal(SimulationStatus.Impossible, ContributionSimulator.ForTargetAverage(position, 10m, 10m).Status);
        Assert.Equal(SimulationStatus.Impossible, ContributionSimulator.ForTargetAverage(position, 10m, 5m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, ContributionSimulator.ForTargetAverage(position, 10m, 20m).Status);
    }

    [Fact]
    public void InversePreservesAnExactNumeratorThatWouldDisappearInADecimalProduct()
    {
        const decimal quantity = 0.1m;
        const decimal capital = 0.1m;
        const decimal target = 1.0000000000000000000000000001m;
        const decimal price = 1.0000000000000000000000000002m;
        Assert.Equal(capital, target * quantity);
        var value = Assert.IsType<TargetAverageOutcome>(ContributionSimulator.ForTargetAverage(new(quantity, capital), price, target).Value);
        Assert.Equal(target, value.Purchase.NewAverageUsd);
        Assert.Equal(0.1m, value.RequiredContributionUsd);
    }
}
