using CryptoInvestmentManagement.Domain.Simulations;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Simulations;

public sealed class SaleSimulatorTests
{
    private static readonly PositionAmounts Bitcoin = new(0.05m, 4000m);
    private const decimal Smallest = 0.0000000000000000000000000001m;

    [Fact]
    public void SaleExampleAgreesInBothModesAndPreservesOriginalCostAndQuantity()
    {
        var sale = Assert.IsType<SaleOutcome>(SaleSimulator.ByPercentage(Bitcoin, 100000m, 25m).Value);
        Assert.Equal(sale, SaleSimulator.ByQuantity(Bitcoin, 100000m, 0.0125m).Value);
        Assert.Equal(0.0125m, sale.SoldQuantity);
        Assert.Equal(25m, sale.SoldPercentage);
        Assert.Equal(1250m, sale.ProceedsUsd);
        Assert.Equal(1000m, sale.SoldCostUsd);
        Assert.Equal(250m, sale.RealizedProfitUsd);
        Assert.Equal(25m, sale.RealizedReturnPercentage);
        Assert.Equal(0.0375m, sale.RemainingQuantity);
        Assert.Equal(3000m, sale.RemainingCostUsd);
        Assert.Equal(3750m, sale.RemainingValueUsd);
        Assert.Equal(750m, sale.RemainingProfitUsd);
        Assert.Equal(25m, sale.RemainingReturnPercentage);
        Assert.Equal(80000m, sale.RemainingAverageUsd);
        Assert.Equal(Bitcoin.InvestedUsd, sale.SoldCostUsd + sale.RemainingCostUsd);
        Assert.Equal(Bitcoin.Quantity, sale.SoldQuantity + sale.RemainingQuantity);
    }

    [Fact]
    public void ZeroAndFullSaleDistinguishDefinedZeroesFromAnAbsentReturnOrAverage()
    {
        var zero = Assert.IsType<SaleOutcome>(SaleSimulator.ByPercentage(Bitcoin, 60000m, 0m).Value);
        Assert.Equal(0m, zero.SoldQuantity);
        Assert.Equal(0m, zero.SoldCostUsd);
        Assert.Equal(0m, zero.ProceedsUsd);
        Assert.Equal(0m, zero.RealizedProfitUsd);
        Assert.Null(zero.RealizedReturnPercentage);
        Assert.Equal(Bitcoin.Quantity, zero.RemainingQuantity);
        Assert.Equal(4000m, zero.RemainingCostUsd);
        Assert.Equal(-1000m, zero.RemainingProfitUsd);
        Assert.Equal(-25m, zero.RemainingReturnPercentage);

        var full = Assert.IsType<SaleOutcome>(SaleSimulator.ByPercentage(Bitcoin, 60000m, 100m).Value);
        Assert.Equal(full, SaleSimulator.ByQuantity(Bitcoin, 60000m, Bitcoin.Quantity).Value);
        Assert.Equal(100m, full.SoldPercentage);
        Assert.Equal(4000m, full.SoldCostUsd);
        Assert.Equal(3000m, full.ProceedsUsd);
        Assert.Equal(-1000m, full.RealizedProfitUsd);
        Assert.Equal(-25m, full.RealizedReturnPercentage);
        Assert.Equal(0m, full.RemainingQuantity);
        Assert.Equal(0m, full.RemainingCostUsd);
        Assert.Equal(0m, full.RemainingValueUsd);
        Assert.Equal(0m, full.RemainingProfitUsd);
        Assert.Null(full.RemainingReturnPercentage);
        Assert.Null(full.RemainingAverageUsd);
    }

    [Fact]
    public void RecurringCostAllocationPreservesBothTotalsAndTheMathematicalAverage()
    {
        var position = new PositionAmounts(3m, 2m);
        foreach (var sold in new[] { 1m, 2m })
        {
            var sale = Assert.IsType<SaleOutcome>(SaleSimulator.ByQuantity(position, 1m, sold).Value);
            Assert.Equal(position.InvestedUsd, sale.SoldCostUsd + sale.RemainingCostUsd);
            Assert.Equal(position.Quantity, sale.SoldQuantity + sale.RemainingQuantity);
            Assert.Equal(2m / 3m, sale.RemainingAverageUsd);
            Assert.InRange(Math.Abs(sale.RemainingCostUsd!.Value / sale.RemainingQuantity - sale.RemainingAverageUsd!.Value), 0m, Smallest);
        }
    }

    [Fact]
    public void RepeatingCostCanUseTheLargerLegPrecisionAndStillConserveCapital()
    {
        var result = SaleSimulator.ByQuantity(new(7m, 1000m), 150m, 1m);
        var sale = Assert.IsType<SaleOutcome>(result.Value);
        Assert.Equal(1000m, sale.SoldCostUsd + sale.RemainingCostUsd);
        Assert.InRange(Math.Abs(sale.SoldCostUsd!.Value - 1000m / 7m), 0m, 0.0000000000000000000000001m);
        Assert.Equal(150m, sale.ProceedsUsd);
    }

    [Fact]
    public void VerySmallAndLargePartialSalesPreserveTheProportionalCost()
    {
        var tiny = Assert.IsType<SaleOutcome>(SaleSimulator.ByPercentage(new(4m * Smallest, 4m * Smallest), 1m, 25m).Value);
        Assert.Equal(Smallest, tiny.SoldQuantity);
        Assert.Equal(Smallest, tiny.SoldCostUsd);
        Assert.Equal(1m, tiny.RemainingAverageUsd);
        var large = new PositionAmounts(decimal.MaxValue - 1m, decimal.MaxValue - 1m);
        var half = Assert.IsType<SaleOutcome>(SaleSimulator.ByPercentage(large, 1m, 50m).Value);
        Assert.Equal(large.Quantity, half.SoldQuantity + half.RemainingQuantity);
        Assert.Equal(large.InvestedUsd, half.SoldCostUsd + half.RemainingCostUsd);
        Assert.Equal(1m, half.RemainingAverageUsd);
    }

    [Fact]
    public void PercentageModeRejectsAQuantityThatWouldDescribeADifferentSale()
    {
        var position = new PositionAmounts(3m * Smallest, 6m * Smallest);
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByPercentage(position, 2m, 50m).Status);
        Assert.Null(SaleSimulator.ByPercentage(position, 2m, 50m).Value);
        Assert.Equal(SimulationStatus.PrecisionLimit,
            SaleSimulator.ByPercentage(new(decimal.MaxValue, decimal.MaxValue), 1m, 50m).Status);
    }

    [Fact]
    public void QuantityModeRejectsAnUnrepresentableRemainingQuantity()
    {
        Assert.Equal(SimulationStatus.PrecisionLimit,
            SaleSimulator.ByQuantity(new(decimal.MaxValue, decimal.MaxValue), 1m, 1.75m).Status);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void RejectsPercentagesOutsideThePosition(int percentage) =>
        Assert.Equal("soldPercentage", SaleSimulator.ByPercentage(Bitcoin, 1m, percentage).Parameter);

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void RejectsQuantitiesOutsideThePosition(int quantity) =>
        Assert.Equal("soldQuantity", SaleSimulator.ByQuantity(Bitcoin, 1m, quantity).Parameter);

    [Theory]
    [InlineData(0, 1, 1, "Quantity")]
    [InlineData(1, 0, 1, "InvestedUsd")]
    [InlineData(1, 1, 0, "salePriceUsd")]
    [InlineData(1, 1, -1, "salePriceUsd")]
    public void BothModesCheckPositionAndSalePrice(int quantity, int cost, int price, string parameter)
    {
        Assert.Equal(parameter, SaleSimulator.ByQuantity(new(quantity, cost), price, 0m).Parameter);
        Assert.Equal(parameter, SaleSimulator.ByPercentage(new(quantity, cost), price, 0m).Parameter);
    }

    [Fact]
    public void PartialSaleReportsMissingPrecisionInsteadOfTreatingItAsZeroOrFullSale()
    {
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByPercentage(new(Smallest, 1m), 1m, 1m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByPercentage(new(Smallest, 1m), 1m, 95m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByQuantity(new(2m, Smallest), 1m, 1m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByQuantity(new(3m, 1m), decimal.MaxValue, 2m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, SaleSimulator.ByQuantity(new(3m, 1m), decimal.MaxValue, 1m).Status);
    }
}
