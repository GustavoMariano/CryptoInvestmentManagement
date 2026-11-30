using CryptoInvestmentManagement.Domain.Simulations;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Simulations;

public sealed class PortfolioSimulatorTests
{
    [Fact]
    public void ProjectionRoundsToTheNearestRepresentableValueAtTheCoefficientBoundary()
    {
        const decimal boundary = 7.9228162514264337593543950335m;
        const decimal change = 0.000000000000000000000000001m;
        var projection = PortfolioSimulator.WithGeneralChange(
            [new(1, "BTC", new(1m, 1m), boundary, "BTCUSD")], change);

        Assert.Equal(boundary, Assert.Single(projection.Value!.Positions).ProjectedPriceUsd);
    }

    private static PortfolioSimulationPosition[] ExamplePositions() =>
    [
        new(50, "BTC", new(0.05m, 4000m), 100000m, "BTCUSD"),
        new(12, "ETH", new(2m, 2000m), 1675m, "ETHUSD")
    ];

    [Fact]
    public void GeneralProjectionExamplePreservesRowsAndCalculatesReturnFromTotals()
    {
        var positions = ExamplePositions();
        var original = positions.ToArray();
        var projection = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(positions, 50m).Value);

        Assert.Equal(original, positions);
        Assert.Equal(original, projection.Positions.Select(row => row.Position));
        Assert.Equal(6000m, projection.InvestedUsd);
        Assert.Equal(8350m, projection.Reference.ValueUsd);
        Assert.Equal(12525m, projection.Projected.ValueUsd);
        Assert.Equal(6525m, projection.Projected.ProfitUsd);
        Assert.Equal(108.75m, projection.Projected.ReturnPercentage);
        Assert.Equal(4175m, projection.ValueChangeUsd);
        Assert.Equal(50m, projection.ValueChangePercentage);
        Assert.Equal(ScenarioCoverage.Complete, projection.Reference.Coverage);
        Assert.Equal(ScenarioCoverage.Complete, projection.Projected.Coverage);
        Assert.Equal(2, projection.Projected.ValuedPositionCount);
        Assert.False(projection.Projected.HasPrecisionLimit);
        Assert.Equal(projection.Projected.ValueUsd, projection.Positions.Sum(row => row.ProjectedValueUsd));
        Assert.Equal(projection.Projected.ProfitUsd, projection.Positions.Sum(row => row.ProjectedProfitUsd));
        Assert.NotEqual(projection.Positions.Average(row => row.ProjectedReturnPercentage), projection.Projected.ReturnPercentage);

        Assert.Collection(projection.Positions, row =>
        {
            Assert.Equal(5000m, row.ReferenceValueUsd);
            Assert.Equal(150000m, row.ProjectedPriceUsd);
            Assert.Equal(7500m, row.ProjectedValueUsd);
            Assert.Equal(3500m, row.ProjectedProfitUsd);
            Assert.Equal(87.5m, row.ProjectedReturnPercentage);
            Assert.Equal(7500m * 100m / 12525m, row.ProjectedAssetWeightPercentage);
        }, row =>
        {
            Assert.Equal(3350m, row.ReferenceValueUsd);
            Assert.Equal(2512.5m, row.ProjectedPriceUsd);
            Assert.Equal(5025m, row.ProjectedValueUsd);
            Assert.Equal(3025m, row.ProjectedProfitUsd);
            Assert.Equal(151.25m, row.ProjectedReturnPercentage);
        });
    }

    [Theory]
    [InlineData(0, 8350, 0)]
    [InlineData(-100, 0, -8350)]
    [InlineData(200, 25050, 16700)]
    public void GeneralProjectionHandlesUnchangedFullLossAndGainAboveOneHundred(int percentage, int value, int difference)
    {
        var outcome = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(ExamplePositions(), percentage).Value);
        Assert.Equal((decimal)value, outcome.Projected.ValueUsd);
        Assert.Equal((decimal)difference, outcome.ValueChangeUsd);
        Assert.Equal((decimal)percentage, outcome.ValueChangePercentage);
        if (percentage == -100)
        {
            Assert.Equal(-6000m, outcome.Projected.ProfitUsd);
            Assert.Equal(-100m, outcome.Projected.ReturnPercentage);
            Assert.All(outcome.Positions, row =>
            {
                Assert.Equal(0m, row.ProjectedPriceUsd);
                Assert.Equal(0m, row.ProjectedValueUsd);
                Assert.Null(row.ProjectedAssetWeightPercentage);
            });
        }
    }

    [Fact]
    public void GeneralProjectionNeverFillsAnAbsentQuoteWithZeroOrReturnsTheSubtotalAsTotal()
    {
        var positions = ExamplePositions();
        positions[1] = positions[1] with { ReferencePriceUsd = null };
        var outcome = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(positions, -100m).Value);
        Assert.Equal(ScenarioCoverage.Partial, outcome.Reference.Coverage);
        Assert.Equal(5000m, outcome.Reference.ValuedSubtotalUsd);
        Assert.Equal(ScenarioCoverage.Partial, outcome.Projected.Coverage);
        Assert.Equal(0m, outcome.Projected.ValuedSubtotalUsd);
        Assert.Null(outcome.Projected.ValueUsd);
        Assert.Null(outcome.Projected.ProfitUsd);
        Assert.Null(outcome.Projected.ReturnPercentage);
        Assert.Null(outcome.ValueChangeUsd);
        Assert.Null(outcome.ValueChangePercentage);
        Assert.Null(outcome.Positions[1].ProjectedPriceUsd);
        Assert.Null(outcome.Positions[1].ProjectedValueUsd);
        Assert.Null(outcome.Positions[0].ProjectedAssetWeightPercentage);
        Assert.False(outcome.Positions[1].ProjectionPrecisionLimited);
    }

    [Fact]
    public void AssetPricesShareAnExplicitMarketAndKeepAmbiguousPositionsDistinct()
    {
        PortfolioSimulationPosition[] positions =
        [
            new(101, "coin", new(1m, 10m), 20m, "PAIR1"),
            new(102, " COIN ", new(2m, 30m), 20m, "PAIR1"),
            new(103, "COIN", new(4m, 50m)),
            new(104, "COIN", new(8m, 60m)),
            new(105, "COIN", new(1m, 2m), null, "PAIR2")
        ];
        var assets = new Dictionary<string, decimal> { ["PAIR1"] = 30m, ["PAIR2"] = 40m, ["COIN"] = 90m };
        var overrides = new Dictionary<int, decimal> { [2] = 0m, [3] = 10m };
        var outcome = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithAssetPrices(positions, assets, overrides).Value);

        Assert.Equal(positions.Select(position => position.Id), outcome.Positions.Select(row => row.Position.Id));
        Assert.Equal(new decimal?[] { 30m, 30m, 0m, 10m, 40m }, outcome.Positions.Select(row => row.ProjectedPriceUsd));
        Assert.Equal(new decimal?[] { 30m, 60m, 0m, 80m, 40m }, outcome.Positions.Select(row => row.ProjectedValueUsd));
        Assert.Equal(ScenarioCoverage.Partial, outcome.Reference.Coverage);
        Assert.Null(outcome.Reference.ValueUsd);
        Assert.Equal(ScenarioCoverage.Complete, outcome.Projected.Coverage);
        Assert.Equal(210m, outcome.Projected.ValueUsd);
        Assert.Equal(58m, outcome.Projected.ProfitUsd);
        Assert.Null(outcome.ValueChangeUsd);

        positions[0] = positions[0] with { Id = 999 };
        assets["PAIR1"] = 999m;
        overrides[2] = 999m;
        Assert.Equal(101, outcome.Positions[0].Position.Id);
        Assert.Equal(30m, outcome.Positions[0].ProjectedPriceUsd);
        Assert.Equal(0m, outcome.Positions[2].ProjectedPriceUsd);
    }

    [Fact]
    public void MissingCustomPriceAllowsCompleteReferenceAndPartialProjectionIndependently()
    {
        var outcome = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithAssetPrices(ExamplePositions(),
            new Dictionary<string, decimal> { ["BTCUSD"] = 80000m }).Value);
        Assert.Equal(ScenarioCoverage.Complete, outcome.Reference.Coverage);
        Assert.Equal(8350m, outcome.Reference.ValueUsd);
        Assert.Equal(ScenarioCoverage.Partial, outcome.Projected.Coverage);
        Assert.Equal(4000m, outcome.Projected.ValuedSubtotalUsd);
        Assert.Null(outcome.Projected.ValueUsd);
        Assert.Null(outcome.Positions[1].ProjectedPriceUsd);
        Assert.Null(outcome.ValueChangeUsd);
    }

    [Fact]
    public void EmptyPortfolioAndUnavailablePricesHaveDifferentCoverageAndValues()
    {
        var empty = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange([], 50m).Value);
        Assert.Empty(empty.Positions);
        Assert.Equal(ScenarioCoverage.Empty, empty.Projected.Coverage);
        Assert.Equal(0m, empty.Projected.ValueUsd);
        Assert.Equal(0m, empty.InvestedUsd);
        Assert.Null(empty.Projected.ReturnPercentage);
        Assert.Null(empty.ValueChangePercentage);

        var absent = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithAssetPrices([new(1, "Unknown", new(1m, 2m))],
            new Dictionary<string, decimal> { ["Unknown"] = 100m }).Value);
        Assert.Equal(ScenarioCoverage.Unavailable, absent.Reference.Coverage);
        Assert.Equal(ScenarioCoverage.Unavailable, absent.Projected.Coverage);
        Assert.Equal(2m, absent.InvestedUsd);
        Assert.Null(absent.Projected.ValueUsd);
        Assert.Null(absent.Projected.ValuedSubtotalUsd);
        Assert.False(absent.Projected.HasPrecisionLimit);
    }

    [Theory]
    [InlineData(0, 1, 10, "BTCUSD")]
    [InlineData(1, 0, 10, "BTCUSD")]
    [InlineData(1, 1, 0, "BTCUSD")]
    [InlineData(1, 1, -1, "BTCUSD")]
    [InlineData(1, 1, 1, " ")]
    public void InvalidPositionValuesOrReferenceAreReportedInsteadOfUsed(int quantity, int cost, int reference, string asset)
    {
        var result = PortfolioSimulator.WithGeneralChange([new(1, "BTC", new(quantity, cost), reference, asset)], 0m);
        Assert.Equal(SimulationStatus.InvalidInput, result.Status);
        Assert.Equal("positions", result.Parameter);
    }

    [Fact]
    public void RejectsInvalidScenarioInputs()
    {
        Assert.Equal("positions", PortfolioSimulator.WithGeneralChange(null!, 0m).Parameter);
        Assert.Equal("positions", PortfolioSimulator.WithGeneralChange([null!], 0m).Parameter);
        Assert.Equal("changePercentage", PortfolioSimulator.WithGeneralChange(ExamplePositions(), -101m).Parameter);
        Assert.Equal("pricesByAsset", PortfolioSimulator.WithAssetPrices([], null!).Parameter);
        Assert.Equal("pricesByAsset", PortfolioSimulator.WithAssetPrices([], new Dictionary<string, decimal> { ["bad"] = -1m }).Parameter);
        Assert.Equal("pricesByAsset", PortfolioSimulator.WithAssetPrices([], new Dictionary<string, decimal> { [""] = 1m }).Parameter);
        Assert.Equal("pricesByUnresolvedPositionIndex", PortfolioSimulator.WithAssetPrices(ExamplePositions(),
            new Dictionary<string, decimal>(), new Dictionary<int, decimal> { [0] = 1m }).Parameter);
        Assert.Equal("pricesByUnresolvedPositionIndex", PortfolioSimulator.WithAssetPrices([],
            new Dictionary<string, decimal>(), new Dictionary<int, decimal> { [0] = 1m }).Parameter);
    }

    [Fact]
    public void ProjectionPreservesTinyChangesAndDistinguishesRangeLimitsFromMissingPrices()
    {
        const decimal tiny = 0.0000000000000000000000000001m;
        var precise = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(
            [new(1, null, new(1m, 1m), 1m)], 0.00000000000000000000000001m).Value);
        Assert.Equal(1m + tiny, precise.Projected.ValueUsd);

        var overflow = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(
            [new(1, null, new(1m, decimal.MaxValue), decimal.MaxValue)], 1m).Value);
        Assert.Equal(decimal.MaxValue, overflow.Reference.ValueUsd);
        Assert.True(overflow.Positions[0].ProjectionPrecisionLimited);
        Assert.True(overflow.Projected.HasPrecisionLimit);
        Assert.Null(overflow.Projected.ValueUsd);

        var underflow = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(
            [new(1, null, new(1m, tiny), tiny)], -99m).Value);
        Assert.True(underflow.Positions[0].ProjectionPrecisionLimited);
        Assert.True(underflow.Projected.HasPrecisionLimit);
        Assert.Null(underflow.Positions[0].ProjectedPriceUsd);
    }

    [Fact]
    public void ConsolidatedOverflowDoesNotEraseValuedRowsAndUnrepresentableComparisonIsReported()
    {
        var large = new PortfolioSimulationPosition(1, "BTC", new(1m, decimal.MaxValue), decimal.MaxValue, "BTCUSD");
        var unrepresentableTotal = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithGeneralChange(
            [large, large with { Id = 2 }], 0m).Value);
        Assert.Equal(ScenarioCoverage.Complete, unrepresentableTotal.Projected.Coverage);
        Assert.Equal(2, unrepresentableTotal.Projected.ValuedPositionCount);
        Assert.True(unrepresentableTotal.Projected.HasPrecisionLimit);
        Assert.Null(unrepresentableTotal.Projected.ValueUsd);
        Assert.Null(unrepresentableTotal.InvestedUsd);
        Assert.All(unrepresentableTotal.Positions, row => Assert.Equal(decimal.MaxValue, row.ProjectedValueUsd));

        const decimal tiny = 0.0000000000000000000000000001m;
        var comparison = Assert.IsType<PortfolioProjectionOutcome>(PortfolioSimulator.WithAssetPrices(
            [new(1, "BTC", new(1m, 1m), tiny, "BTCUSD")],
            new Dictionary<string, decimal> { ["BTCUSD"] = 1m }).Value);
        Assert.NotNull(comparison.ValueChangeUsd);
        Assert.True(comparison.ComparisonPrecisionLimited);
        Assert.Null(comparison.ValueChangePercentage);
    }
}
