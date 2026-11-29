using CryptoInvestmentManagement.Domain.Simulations;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Simulations;

public sealed class PositionSimulatorTests
{
    private static readonly PositionAmounts Bitcoin = new(0.05m, 4000m);
    private const decimal Smallest = 0.0000000000000000000000000001m;

    [Fact]
    public void FutureValueExampleUsesCostBasisAndComparesWithAnOptionalReference()
    {
        var value = Assert.IsType<FutureValueOutcome>(PositionSimulator.FutureValue(Bitcoin, 120000m, 100000m).Value);
        Assert.Equal(80000m, value.AveragePriceUsd);
        Assert.Equal(value.AveragePriceUsd, value.BreakEvenPriceUsd);
        Assert.Equal(4000m, value.InvestedUsd);
        Assert.Equal(120000m, value.FuturePriceUsd);
        Assert.Equal(6000m, value.FutureValueUsd);
        Assert.Equal(2000m, value.ProjectedProfitUsd);
        Assert.Equal(50m, value.ProjectedReturnPercentage);
        Assert.Equal(5000m, value.ReferenceValueUsd);
        Assert.Equal(1000m, value.ValueChangeUsd);
        Assert.Equal(20m, value.ValueChangePercentage);
    }

    [Theory]
    [InlineData(0, 0, -4000, -100)]
    [InlineData(60000, 3000, -1000, -25)]
    [InlineData(80000, 4000, 0, 0)]
    public void AZeroFuturePriceIsAFullLossAndAnAbsentReferenceIsNotZero(int price, int value, int profit, int percentage)
    {
        var forecast = Assert.IsType<FutureValueOutcome>(PositionSimulator.FutureValue(Bitcoin, price).Value);
        Assert.Equal((decimal)value, forecast.FutureValueUsd);
        Assert.Equal((decimal)profit, forecast.ProjectedProfitUsd);
        Assert.Equal((decimal)percentage, forecast.ProjectedReturnPercentage);
        Assert.Null(forecast.ReferenceValueUsd);
        Assert.Null(forecast.ValueChangeUsd);
        Assert.Null(forecast.ValueChangePercentage);
    }

    [Fact]
    public void FutureValueSupportsVerySmallPricesAndSeparatesPrecisionLimits()
    {
        var tiny = Assert.IsType<FutureValueOutcome>(PositionSimulator.FutureValue(new(1m, Smallest), 2m * Smallest).Value);
        Assert.Equal(2m * Smallest, tiny.FutureValueUsd);
        Assert.Equal(Smallest, tiny.ProjectedProfitUsd);
        Assert.Equal(100m, tiny.ProjectedReturnPercentage);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.FutureValue(new(0.1m, Smallest), Smallest).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.FutureValue(new(2m, 1m), decimal.MaxValue).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.FutureValue(new(2m, 1m), 1m, decimal.MaxValue).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.FutureValue(new(1m, Smallest), decimal.MaxValue).Status);
    }

    [Fact]
    public void FutureValueRejectsNegativeHypotheticalAndNonpositiveReferencePrices()
    {
        Assert.Equal("futurePriceUsd", PositionSimulator.FutureValue(Bitcoin, -1m).Parameter);
        Assert.Equal("referencePriceUsd", PositionSimulator.FutureValue(Bitcoin, 1m, 0m).Parameter);
        Assert.Equal("referencePriceUsd", PositionSimulator.FutureValue(Bitcoin, 1m, -1m).Parameter);
    }

    [Fact]
    public void ProfitTargetExampleAgreesAcrossBothEntryModes()
    {
        var profit = Assert.IsType<ProfitTargetOutcome>(PositionSimulator.QuoteForProfit(Bitcoin, 2000m).Value);
        var percentage = Assert.IsType<ProfitTargetOutcome>(PositionSimulator.QuoteForReturn(Bitcoin, 50m).Value);
        Assert.Equal(profit, percentage);
        Assert.Equal(120000m, profit.RequiredPriceUsd);
        Assert.Equal(6000m, profit.RequiredValueUsd);
        Assert.Equal(2000m, profit.DesiredProfitUsd);
        Assert.Equal(50m, profit.DesiredReturnPercentage);
        Assert.Equal(80000m, profit.AveragePriceUsd);
    }

    [Fact]
    public void ZeroTargetsAreEquivalentToBreakEvenAndLargePercentagesAreAllowed()
    {
        var breakEven = Assert.IsType<BreakEvenOutcome>(PositionSimulator.BreakEven(Bitcoin).Value);
        var zero = Assert.IsType<ProfitTargetOutcome>(PositionSimulator.QuoteForReturn(Bitcoin, 0m).Value);
        Assert.Equal(PositionSimulator.QuoteForProfit(Bitcoin, 0m).Value, zero);
        Assert.Equal(breakEven.BreakEvenPriceUsd, zero.RequiredPriceUsd);
        Assert.Equal(0m, zero.DesiredProfitUsd);
        Assert.Equal(0m, zero.DesiredReturnPercentage);
        var gain = Assert.IsType<ProfitTargetOutcome>(PositionSimulator.QuoteForReturn(Bitcoin, 250m).Value);
        Assert.Equal(10000m, gain.DesiredProfitUsd);
        Assert.Equal(280000m, gain.RequiredPriceUsd);
    }

    [Fact]
    public void ProfitTargetAvoidsIntermediateOverflowAndRejectsUnrepresentableResults()
    {
        var capital = new PositionAmounts(1m, 50000000000000000000000000000m);
        var result = Assert.IsType<ProfitTargetOutcome>(PositionSimulator.QuoteForReturn(capital, 50m).Value);
        Assert.Equal(75000000000000000000000000000m, result.RequiredPriceUsd);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.QuoteForReturn(capital, 100m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.QuoteForProfit(capital, decimal.MaxValue).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.QuoteForReturn(new(1m, Smallest), 1m).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.QuoteForProfit(new(1m, 100m), Smallest).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.QuoteForProfit(new(Smallest, 1m), 10m).Status);
    }

    [Fact]
    public void BreakEvenExampleReportsRelationAndRequiredVariationAtDecimalPrecision()
    {
        var value = Assert.IsType<BreakEvenOutcome>(PositionSimulator.BreakEven(Bitcoin, 60000m).Value);
        Assert.Equal(80000m, value.BreakEvenPriceUsd);
        Assert.Equal(60000m, value.ReferencePriceUsd);
        Assert.Equal(20000m, value.RequiredChangeUsd);
        Assert.Equal(33.333333333333333333333333333m, value.RequiredChangePercentage);
        Assert.Equal(BreakEvenRelation.Below, value.ReferenceRelation);
    }

    [Fact]
    public void BreakEvenWorksWithoutReferenceAndDistinguishesAtAndAbove()
    {
        var absent = Assert.IsType<BreakEvenOutcome>(PositionSimulator.BreakEven(Bitcoin).Value);
        Assert.Null(absent.ReferencePriceUsd);
        Assert.Null(absent.RequiredChangeUsd);
        Assert.Null(absent.RequiredChangePercentage);
        Assert.Null(absent.ReferenceRelation);
        var at = Assert.IsType<BreakEvenOutcome>(PositionSimulator.BreakEven(Bitcoin, 80000m).Value);
        Assert.Equal(BreakEvenRelation.At, at.ReferenceRelation);
        Assert.Equal(0m, at.RequiredChangeUsd);
        Assert.Equal(0m, at.RequiredChangePercentage);
        var above = Assert.IsType<BreakEvenOutcome>(PositionSimulator.BreakEven(Bitcoin, 100000m).Value);
        Assert.Equal(BreakEvenRelation.Above, above.ReferenceRelation);
        Assert.Equal(-20000m, above.RequiredChangeUsd);
        Assert.Equal(-20m, above.RequiredChangePercentage);
    }

    [Fact]
    public void BreakEvenReportsReferenceAndDivisionLimits()
    {
        Assert.Equal("referencePriceUsd", PositionSimulator.BreakEven(Bitcoin, 0m).Parameter);
        Assert.Equal("referencePriceUsd", PositionSimulator.BreakEven(Bitcoin, -1m).Parameter);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.BreakEven(new(Smallest, decimal.MaxValue)).Status);
        Assert.Equal(SimulationStatus.PrecisionLimit, PositionSimulator.BreakEven(Bitcoin, Smallest).Status);
    }

    [Theory]
    [InlineData(0, 1, "Quantity")]
    [InlineData(-1, 1, "Quantity")]
    [InlineData(1, 0, "InvestedUsd")]
    [InlineData(1, -1, "InvestedUsd")]
    public void SharedPositionValidationPreventsDivisionByZero(int quantity, int capital, string parameter)
    {
        var position = new PositionAmounts(quantity, capital);
        Assert.Equal(parameter, PositionSimulator.FutureValue(position, 1m).Parameter);
        Assert.Equal(parameter, PositionSimulator.QuoteForProfit(position, 1m).Parameter);
        Assert.Equal(parameter, PositionSimulator.QuoteForReturn(position, 1m).Parameter);
        Assert.Equal(parameter, PositionSimulator.BreakEven(position).Parameter);
    }

    [Fact]
    public void ProfitTargetsRejectNegativeValuesInBothModes()
    {
        Assert.Equal("desiredProfitUsd", PositionSimulator.QuoteForProfit(Bitcoin, -1m).Parameter);
        Assert.Equal("desiredReturnPercentage", PositionSimulator.QuoteForReturn(Bitcoin, -1m).Parameter);
    }
}
