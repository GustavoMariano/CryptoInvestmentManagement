using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Portfolio;

public class PortfolioCalculatorTests
{
    [Fact]
    public void UnknownCostDoesNotHideValueOrImplyPortfolioProfit()
    {
        var summary = PortfolioCalculator.Calculate([(new Coin(1, "KNOWN", 2, 20, 0), 15m),
            (new Coin(2, "UNKNOWN", 4, null, 0), 7m)]);
        Assert.Equal(58m, summary.CurrentValue);
        Assert.Null(summary.TotalInvested);
        Assert.Null(summary.TotalProfit);
        Assert.Null(summary.ReturnPercentage);
        Assert.Equal(10m, summary.Positions[0].UnrealizedProfit);
        Assert.Equal(100m, summary.Positions[0].InvestedWeightPercentage);
        var unknown = summary.Positions[1];
        Assert.Equal(28m, unknown.CurrentValue);
        Assert.Null(unknown.AveragePurchaseValue);
        Assert.Null(unknown.InvestedWeightPercentage);
        Assert.Null(unknown.UnrealizedProfit);
    }

    [Theory]
    [InlineData(100000, 5000, 1000, 25)]
    [InlineData(60000, 3000, -1000, -25)]
    [InlineData(80000, 4000, 0, 0)]
    public void Calculate_WithOnePosition_ValuesPositionAndTotals(int price, int current, int profit, int percent)
    {
        var coin = new Coin(7, "BTC", 0.05m, 4000m, 4800m);

        var summary = PortfolioCalculator.Calculate([(coin, price)]);

        var row = Assert.Single(summary.Positions);
        Assert.Equal(80000m, row.AveragePurchaseValue);
        Assert.Equal((decimal)price, row.UnitPriceUsd);
        Assert.Equal((decimal)current, row.CurrentValue);
        Assert.Equal((decimal)profit, row.UnrealizedProfit);
        Assert.Equal((decimal)percent, row.ReturnPercentage);
        Assert.Equal(100m, row.AssetWeightPercentage);
        Assert.Equal(100m, row.InvestedWeightPercentage);
        Assert.Equal(4800m, row.TargetProfitPrice);
        Assert.Equal(4800m, summary.TotalLegacyTarget);
        Assert.Equal(4000m, summary.TotalInvested);
        Assert.Equal((decimal)current, summary.CurrentValue);
        Assert.Equal((decimal)profit, summary.TotalProfit);
        Assert.Equal((decimal)percent, summary.ReturnPercentage);
    }

    [Fact]
    public void Calculate_WithMultiplePositions_WeightsReturnByInvestedCapitalAndDistinguishesWeights()
    {
        var bitcoin = new Coin(7, "BTC", 0.05m, 4000m, 4800m);
        var ether = new Coin(8, "ETH", 1m, 1000m, -1.25m);

        var summary = PortfolioCalculator.Calculate([(bitcoin, 100000m), (ether, 750m)]);

        Assert.Equal(5000m, summary.TotalInvested);
        Assert.Equal(5750m, summary.CurrentValue);
        Assert.Equal(750m, summary.TotalProfit);
        Assert.Equal(15m, summary.ReturnPercentage);
        Assert.Equal(4798.75m, summary.TotalLegacyTarget);
        Assert.Equal(2, summary.ValuedPositionCount);
        Assert.Collection(summary.Positions,
            first =>
            {
                Assert.Equal(86.95652173913043478260869565m, first.AssetWeightPercentage);
                Assert.Equal(80m, first.InvestedWeightPercentage);
            },
            second =>
            {
                Assert.Equal(13.043478260869565217391304348m, second.AssetWeightPercentage);
                Assert.Equal(20m, second.InvestedWeightPercentage);
                Assert.Equal(-1.25m, second.TargetProfitPrice);
            });
    }

    [Fact]
    public void Calculate_AfterLastPositionIsRemoved_ResetsTotalsAndLeavesReturnUndefined()
    {
        var previous = PortfolioCalculator.Calculate([(new Coin(7, "BTC", 1m, 4m, 5m), 10m)]);
        Assert.Equal(10m, previous.CurrentValue);

        var empty = PortfolioCalculator.Calculate([]);

        Assert.Empty(empty.Positions);
        Assert.Equal(0, empty.ValuedPositionCount);
        Assert.Equal(0m, empty.TotalInvested);
        Assert.Equal(0m, empty.CurrentValue);
        Assert.Equal(0m, empty.ValuedSubtotal);
        Assert.Equal(0m, empty.TotalProfit);
        Assert.Equal(0m, empty.TotalLegacyTarget);
        Assert.Null(empty.ReturnPercentage);
    }

    [Fact]
    public void Calculate_WithRepeatedSymbols_KeepsPositionsAndLegacyTargetsSeparate()
    {
        var first = new Coin(7, "BTC", 1m, 4m, 2.5m);
        var second = new Coin(8, "BTC", 2m, 6m, -1m);

        var summary = PortfolioCalculator.Calculate([(first, 5m), (second, 5m)]);
        first.AmountInvested = 100m;

        Assert.Equal(new[] { 7, 8 }, summary.Positions.Select(row => row.Id));
        Assert.Equal(4m, summary.Positions[0].AmountInvested);
        Assert.Equal(15m, summary.CurrentValue);
        Assert.Equal(1.5m, summary.TotalLegacyTarget);
    }

    [Fact]
    public void Calculate_WithTinyQuantity_PreservesFractionalCurrentValue()
    {
        var coin = new Coin(7, "BTC", 0.00000001m, 0.0008m, 0m);

        var row = Assert.Single(PortfolioCalculator.Calculate([(coin, 100000m)]).Positions);

        Assert.Equal(0.001m, row.CurrentValue);
        Assert.Equal(0.0002m, row.UnrealizedProfit);
    }

    [Fact]
    public void Calculate_WithTinyUnitPrice_SubtractsOriginalCapital()
    {
        var coin = new Coin(7, "TEST", 10_000_000m, 1m, 0m);

        var row = Assert.Single(PortfolioCalculator.Calculate([(coin, 0.00000015m)]).Positions);

        Assert.Equal(0.0000001m, row.AveragePurchaseValue);
        Assert.Equal(1.50m, row.CurrentValue);
        Assert.Equal(0.50m, row.UnrealizedProfit);
        Assert.Equal(50m, row.ReturnPercentage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Calculate_WithUnavailableQuote_DoesNotTreatMissingPriceAsZero(int? quote)
    {
        var summary = PortfolioCalculator.Calculate([(new Coin(1, "BTC", 1m, 5m, 20m), quote)]);

        var row = Assert.Single(summary.Positions);
        Assert.Null(row.UnitPriceUsd);
        Assert.Null(row.CurrentValue);
        Assert.Null(row.UnrealizedProfit);
        Assert.Null(row.ReturnPercentage);
        Assert.Null(row.AssetWeightPercentage);
        Assert.Equal(100m, row.InvestedWeightPercentage);
        Assert.Equal(5m, summary.TotalInvested);
        Assert.Equal(0, summary.ValuedPositionCount);
        Assert.Null(summary.ValuedSubtotal);
        Assert.Null(summary.CurrentValue);
        Assert.Null(summary.TotalProfit);
        Assert.Null(summary.ReturnPercentage);
    }

    [Fact]
    public void Calculate_WithPartialCoverage_SeparatesValuedSubtotalFromCompleteTotals()
    {
        var first = new Coin(1, "BTC", 0.05m, 4000m, 0m);
        var second = new Coin(2, "ETH", 1m, 1000m, 0m);

        var summary = PortfolioCalculator.Calculate([(first, 100000m), (second, null)]);

        Assert.Equal(1, summary.ValuedPositionCount);
        Assert.Equal(5000m, summary.TotalInvested);
        Assert.Equal(5000m, summary.ValuedSubtotal);
        Assert.Null(summary.CurrentValue);
        Assert.Null(summary.TotalProfit);
        Assert.Null(summary.ReturnPercentage);
        Assert.Equal(25m, summary.Positions[0].ReturnPercentage);
        Assert.Equal(80m, summary.Positions[0].InvestedWeightPercentage);
        Assert.All(summary.Positions, row => Assert.Null(row.AssetWeightPercentage));
        Assert.Equal(20m, summary.Positions[1].InvestedWeightPercentage);
    }

    [Theory]
    [InlineData("BTC", 0, 10)]
    [InlineData(" ", 1, 10)]
    public void Calculate_WithInvalidPosition_LeavesValuationUndefined(string symbol, int quantity, int capital)
    {
        var summary = PortfolioCalculator.Calculate([(new Coin(1, symbol, quantity, capital, 50m), 100m)]);

        var row = Assert.Single(summary.Positions);
        Assert.Null(row.CurrentValue);
        Assert.Null(row.UnrealizedProfit);
        Assert.Null(row.ReturnPercentage);
        Assert.Equal(50m, row.TargetProfitPrice);
        Assert.Equal(capital == 0 ? null : (decimal?)capital, summary.TotalInvested);
        Assert.Null(summary.CurrentValue);
    }

    [Fact]
    public void MixedCoverageUsesSeparateCapitalValueAndMatchedPerformance()
    {
        var totals = PortfolioCalculator.Calculate([
            (new Coin(1, "A", 1m, 100m, 0m), 150m),
            (new Coin(2, "B", 1m, 200m, 0m), 100m),
            (new Coin(3, "C", 1m, null, 0m), 50m),
            (new Coin(4, "D", 1m, 100m, 0m), null)
        ]);
        Assert.Equal(400m, totals.Consolidated.Invested);
        Assert.Equal(300m, totals.Consolidated.Value);
        Assert.Equal(-50m, totals.Consolidated.Profit);
        Assert.Equal(-16.6667m, decimal.Round(totals.Consolidated.Return!.Value, 4));
        Assert.Equal(3, totals.Consolidated.CostCount);
        Assert.Equal(3, totals.ValuedPositionCount);
        Assert.Equal(2, totals.Consolidated.MatchedCount);
        Assert.Null(totals.CurrentValue);
        Assert.Null(totals.TotalProfit);
    }

    [Fact]
    public void InvestedWeightIncludesEstimatesAndZeroCostsButExcludesIncompleteCosts()
    {
        var estimated = new Coin(2, "ESTIMATED", 1m, 75m, 0m)
        {
            Acquisition = new(1m, 0m, 75m, true, "Synthetic estimate")
        };
        var partial = new Coin(4, "PARTIAL", 1m, null, 0m)
        {
            Acquisition = new(1m, 0m, 10m, false, "Synthetic partial cost", KnownRemainingUsd: 10m)
        };
        var summary = PortfolioCalculator.Calculate([
            (new Coin(1, "KNOWN", 1m, 25m, 0m), 50m),
            (estimated, null),
            (new Coin(3, "FREE", 1m, 0m, 0m), 10m),
            (partial, 20m)
        ]);

        Assert.Equal(100m, summary.Consolidated.Invested);
        Assert.Equal(3, summary.Consolidated.CostCount);
        Assert.True(summary.Consolidated.HasEstimatedCost);
        Assert.Equal(new decimal?[] { 25m, 75m, 0m, null },
            summary.Positions.Select(row => row.InvestedWeightPercentage));
    }

    [Fact]
    public void ZeroCapitalAndZeroProfitAreDistinctFromUnavailableValues()
    {
        var free = PortfolioCalculator.Calculate([(new Coin(1, "FREE", 1m, 0m, 0m), 20m)]);
        Assert.Equal(new PortfolioConsolidation(0m, 20m, 20m, null, 1, 1, false), free.Consolidated);
        Assert.Null(Assert.Single(free.Positions).InvestedWeightPercentage);
        var even = PortfolioCalculator.Calculate([(new Coin(1, "EVEN", 1m, 20m, 0m), 20m)]).Consolidated;
        Assert.Equal(0m, even.Profit);
        Assert.Equal(0m, even.Return);
        var unknown = PortfolioCalculator.Calculate([(new Coin(1, "UNKNOWN", 1m, null, 0m), null)]).Consolidated;
        Assert.Equal(new PortfolioConsolidation(null, null, null, null, 0, 0, false), unknown);
    }

    [Fact]
    public void Calculate_WithUnrepresentableProducts_KeepsPositionsWithoutInventingValue()
    {
        const decimal smallest = 0.0000000000000000000000000001m;
        var large = new Coin(1, "BTC", 2m, 1m, 0m);
        var tiny = new Coin(2, "TEST", 0.1m, 1m, 0m);

        var summary = PortfolioCalculator.Calculate([(large, decimal.MaxValue), (tiny, smallest)]);

        Assert.All(summary.Positions, row => Assert.Null(row.CurrentValue));
        Assert.Equal(0, summary.ValuedPositionCount);
        Assert.Equal(2m, summary.TotalInvested);
    }

    [Fact]
    public void Calculate_WithOverflowedTotals_PreservesIndividuallyRepresentableValues()
    {
        var first = new Coin(1, "BTC", 1m, decimal.MaxValue, decimal.MaxValue);
        var second = new Coin(2, "ETH", 1m, 10m, 1m);

        var summary = PortfolioCalculator.Calculate([(first, decimal.MaxValue), (second, 10m)]);

        Assert.Equal(2, summary.ValuedPositionCount);
        Assert.Null(summary.TotalInvested);
        Assert.Null(summary.CurrentValue);
        Assert.Null(summary.ValuedSubtotal);
        Assert.Null(summary.TotalLegacyTarget);
        Assert.Null(summary.TotalProfit);
        Assert.Equal(decimal.MaxValue, summary.Positions[0].CurrentValue);
        Assert.Equal(10m, summary.Positions[1].CurrentValue);
    }

    [Fact]
    public void SignedLegacyTargetsCancelExactlyBeforeTheTotalIsRounded()
    {
        var a = new Coin(1, "BTC", 1m, 1m, decimal.MaxValue);
        var b = new Coin(2, "ETH", 1m, 1m, 1m);
        var c = new Coin(3, "SOL", 1m, 1m, -decimal.MaxValue);

        Assert.Equal(1m, PortfolioCalculator.Calculate([(a, null), (b, null), (c, null)]).TotalLegacyTarget);
        Assert.Equal(1m, PortfolioCalculator.Calculate([(a, null), (c, null), (b, null)]).TotalLegacyTarget);
    }

    [Fact]
    public void Calculate_WithLargestPosition_AvoidsOverflowWhenCalculatingWeights()
    {
        var coin = new Coin(1, "BTC", 1m, decimal.MaxValue, 0m);
        var summary = PortfolioCalculator.Calculate([(coin, decimal.MaxValue)]);

        var row = Assert.Single(summary.Positions);
        Assert.Equal(100m, row.AssetWeightPercentage);
        Assert.Equal(100m, row.InvestedWeightPercentage);
        Assert.Equal(0m, summary.ReturnPercentage);
    }

    [Fact]
    public void Calculate_WithReturnBeyondDecimalRange_LeavesReturnUnavailable()
    {
        var coin = new Coin(1, "TEST", 1m, 0.0000000000000000000000000001m, 0m);

        var summary = PortfolioCalculator.Calculate([(coin, 10m)]);

        Assert.Equal(10m, summary.CurrentValue);
        Assert.Null(Assert.Single(summary.Positions).ReturnPercentage);
        Assert.Null(summary.ReturnPercentage);
    }

    [Fact]
    public void Calculate_WithSmallButRepresentableWeight_DoesNotRoundBeforeScaling()
    {
        const decimal smallest = 0.0000000000000000000000000001m;
        var first = new Coin(1, "TEST", 1m, smallest, 0m);
        var second = new Coin(2, "BTC", 1m, 100m, 0m);

        var summary = PortfolioCalculator.Calculate([(first, smallest), (second, 100m)]);

        Assert.Equal(smallest, summary.Positions[0].AssetWeightPercentage);
        Assert.Equal(smallest, summary.Positions[0].InvestedWeightPercentage);
    }

    [Fact]
    public void Calculate_WithWeightBelowDecimalRange_LeavesWeightUnavailable()
    {
        const decimal smallest = 0.0000000000000000000000000001m;
        var first = new Coin(1, "TEST", 1m, smallest, 0m);
        var second = new Coin(2, "BTC", 1m, 10000m, 0m);

        var summary = PortfolioCalculator.Calculate([(first, smallest), (second, 10000m)]);

        Assert.Null(summary.Positions[0].AssetWeightPercentage);
        Assert.Null(summary.Positions[0].InvestedWeightPercentage);
    }
}
