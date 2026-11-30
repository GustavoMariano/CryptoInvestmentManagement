using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.Portfolio;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Goals;

public sealed class GoalEvaluationTests
{
    private static readonly GoalQuote Btc = new(120000m, GoalDataQuality.Fresh);
    private static readonly IReadOnlyDictionary<string, GoalQuote> Quotes = new Dictionary<string, GoalQuote> { ["BTC"] = Btc };
    private static readonly Coin First = new(7, " btc ", 0.05m, 4000m, 6000m);
    private static readonly Coin Second = new(8, "BTC", 0.025m, 1500m, 0m);

    public static TheoryData<GoalDraft, decimal> Types => new()
    {
        { new(GoalType.PortfolioValue, 9000m), 9000m },
        { new(GoalType.PortfolioProfit, 3500m), 3500m },
        { new(GoalType.PortfolioReturn, 3500m * 100m / 5500m), 3500m * 100m / 5500m },
        { new(GoalType.AssetQuantity, 0.075m, " btc "), 0.075m },
        { new(GoalType.AssetAveragePrice, 5500m / 0.075m, "btc"), 5500m / 0.075m },
        { new(GoalType.AssetQuote, 120000m, "BTC"), 120000m },
        { new(GoalType.PositionValue, 6000m, PositionId: 7), 6000m },
        { new(GoalType.PositionProfit, 2000m, PositionId: 7), 2000m },
        { new(GoalType.PositionReturn, 50m, PositionId: 7), 50m }
    };

    [Theory]
    [MemberData(nameof(Types))]
    public void AllNineTypesReachTheirExactThresholdFromTheSameEvaluation(GoalDraft draft, decimal current)
    {
        var evaluation = Evaluate(draft, PortfolioCalculator.Calculate([(First, 120000m), (Second, 120000m)]));
        Assert.Equal(current, evaluation.Current);
        Assert.Equal(current, evaluation.Desired);
        Assert.Equal(GoalState.Achieved, evaluation.State);
        Assert.Equal(0m, evaluation.Distance);
        Assert.Equal(0m, evaluation.DistancePercentage);
        Assert.Equal(100m, evaluation.RawProgressPercentage);
        Assert.Equal(100m, evaluation.VisualProgressPercentage);
    }

    [Fact]
    public void GrowthProgressRetainsExcessLossAndDistanceAndCanBecomeUnachieved()
    {
        var draft = new GoalDraft(GoalType.PositionProfit, 1000m, PositionId: 7);
        var above = Evaluate(draft, PortfolioCalculator.Calculate([(First, 120000m)]));
        Assert.Equal(GoalState.Achieved, above.State);
        Assert.Equal(200m, above.RawProgressPercentage);
        Assert.Equal(100m, above.VisualProgressPercentage);
        Assert.Equal(-1000m, above.Distance);
        Assert.Equal(1000m, above.AbsoluteDistance);
        Assert.Equal(-100m, above.DistancePercentage);

        var loss = Evaluate(draft, PortfolioCalculator.Calculate([(First, 40000m)]),
            new Dictionary<string, GoalQuote> { ["BTC"] = new(40000m, GoalDataQuality.Fresh) });
        Assert.Equal(-2000m, loss.Current);
        Assert.Equal(GoalState.InProgress, loss.State);
        Assert.Equal(-200m, loss.RawProgressPercentage);
        Assert.Equal(0m, loss.VisualProgressPercentage);
        Assert.Equal(3000m, loss.Distance);
    }

    [Fact]
    public void WeightedAverageUsesTheOppositeDirectionAndWorksOffline()
    {
        var draft = new GoalDraft(GoalType.AssetAveragePrice, 70000m, "BTC");
        var offline = PortfolioCalculator.Calculate([(First, null), (Second, null)]);
        var pending = Evaluate(draft, offline, new Dictionary<string, GoalQuote>());
        Assert.Equal(5500m / 0.075m, pending.Current);
        Assert.Equal(GoalDataQuality.Holdings, pending.Quality);
        Assert.Equal(GoalState.InProgress, pending.State);
        Assert.InRange(pending.RawProgressPercentage!.Value, 95.4545m, 95.4546m);
        Assert.Equal(pending.Current - pending.Desired, pending.Distance);

        var passed = Evaluate(draft with { Desired = 80000m }, offline);
        Assert.Equal(GoalState.Achieved, passed.State);
        Assert.True(passed.RawProgressPercentage > 100m);
        Assert.Equal(100m, passed.VisualProgressPercentage);
        Assert.True(passed.Distance < 0m);
    }

    [Theory]
    [InlineData(GoalType.PortfolioProfit)]
    [InlineData(GoalType.PortfolioReturn)]
    [InlineData(GoalType.PositionProfit)]
    [InlineData(GoalType.PositionReturn)]
    public void ZeroGoalsRepresentBreakEvenWithoutDividingByTheTarget(GoalType type)
    {
        var position = type is GoalType.PositionProfit or GoalType.PositionReturn;
        var draft = new GoalDraft(type, 0m, PositionId: position ? 7 : null);
        var result = Evaluate(draft, PortfolioCalculator.Calculate([(First, 80000m)]));
        Assert.Equal(GoalState.Achieved, result.State);
        Assert.Equal(0m, result.Current);
        Assert.Null(result.VisualProgressPercentage);
        Assert.Null(result.RawProgressPercentage);
        Assert.Null(result.DistancePercentage);
        Assert.Equal(0m, result.Distance);
        Assert.Equal(GoalState.InProgress, Evaluate(draft, PortfolioCalculator.Calculate([(First, 60000m)])).State);
    }

    [Fact]
    public void PartialPortfoliosMissingPositionsAndStaleQuotesRemainDistinct()
    {
        var partial = PortfolioCalculator.Calculate([(First, 120000m), (Second, null)]);
        var stale = new Dictionary<string, GoalQuote> { ["BTC"] = new(120000m, GoalDataQuality.Stale) };
        Assert.Equal(GoalState.InsufficientData, Evaluate(new(GoalType.PortfolioValue, 5000m), partial, stale).State);
        Assert.Equal(GoalState.InsufficientData, Evaluate(new(GoalType.PortfolioProfit, 0m), partial, stale).State);
        Assert.Equal(GoalState.InsufficientData, Evaluate(new(GoalType.PortfolioReturn, 0m), partial, stale).State);
        Assert.Equal(GoalState.MissingPosition, Evaluate(new(GoalType.PositionValue, 5000m, PositionId: 99), partial).State);
        Assert.Equal(GoalState.InsufficientData, Evaluate(new(GoalType.PositionValue, 5000m, PositionId: 8), partial).State);

        var valued = Evaluate(new(GoalType.PositionValue, 5000m, PositionId: 7), partial, stale);
        Assert.Equal(GoalState.Achieved, valued.State);
        Assert.Equal(6000m, valued.Current);
        Assert.True(valued.UsesStaleQuote);
        var staleTotal = Evaluate(new(GoalType.PortfolioValue, 5000m), PortfolioCalculator.Calculate([(First, 120000m)]), stale);
        Assert.True(staleTotal.UsesStaleQuote);
    }

    [Fact]
    public void EmptyHoldingsCanHaveZeroQuantityAndAnExistingReferenceButNoAverageOrReturn()
    {
        var empty = PortfolioCalculator.Calculate([]);
        Assert.Equal(0m, Evaluate(new(GoalType.PortfolioValue, 100m), empty).Current);
        Assert.Null(Evaluate(new(GoalType.PortfolioReturn, 0m), empty).Current);
        Assert.Equal(0m, Evaluate(new(GoalType.AssetQuantity, 1m, "BTC"), empty).Current);
        Assert.Null(Evaluate(new(GoalType.AssetAveragePrice, 1m, "BTC"), empty).Current);
        Assert.Equal(120000m, Evaluate(new(GoalType.AssetQuote, 100000m, "BTC"), empty).Current);
        Assert.Null(Evaluate(new(GoalType.AssetQuote, 1m, "ETH"), empty).Current);
    }

    [Theory]
    [InlineData(GoalType.AssetQuantity)]
    [InlineData(GoalType.AssetAveragePrice)]
    [InlineData(GoalType.AssetQuote)]
    public void ProvenAmbiguityPreventsGroupingOrApplyingACachedQuote(GoalType type)
    {
        var ambiguous = new Dictionary<string, GoalQuote> { ["BTC"] = Btc with { IsAmbiguous = true } };
        var evaluation = Evaluate(new(type, 1m, "BTC"), PortfolioCalculator.Calculate([(First, 120000m), (Second, 120000m)]), ambiguous);
        Assert.Equal(GoalState.InsufficientData, evaluation.State);
        Assert.Null(evaluation.Current);
    }

    [Fact]
    public void OverflowIsReportedWithoutInventingProgressOrLosingAnAvailableCurrentValue()
    {
        var maximum = new Coin(12, "BTC", decimal.MaxValue, decimal.MaxValue, 0m);
        var overflow = PortfolioCalculator.Calculate([(maximum, null),
            (new Coin(13, "BTC", decimal.MaxValue, decimal.MaxValue, 0m), null)]);
        Assert.Null(Evaluate(new(GoalType.AssetQuantity, 1m, "BTC"), overflow).Current);
        Assert.Null(Evaluate(new(GoalType.AssetAveragePrice, 1m, "BTC"), overflow).Current);
        var quote = new Dictionary<string, GoalQuote> { ["BTC"] = new(1m, GoalDataQuality.Cached) };
        var extreme = new Coin(14, "BTC", 1m, decimal.MaxValue, 0m);
        var loss = Evaluate(new(GoalType.PositionProfit, decimal.MaxValue, PositionId: 14),
            PortfolioCalculator.Calculate([(extreme, 1m)]), quote);
        Assert.True(loss.Current < 0m);
        Assert.Null(loss.Distance);
        Assert.Equal(0m, loss.VisualProgressPercentage);
        var tinyTarget = Evaluate(new(GoalType.AssetQuantity, 0.0000000000000000000000000001m, "BTC"),
            PortfolioCalculator.Calculate([(maximum, null)]));
        Assert.Null(tinyTarget.RawProgressPercentage);
        Assert.Equal(100m, tinyTarget.VisualProgressPercentage);
    }

    [Theory]
    [InlineData(GoalType.PortfolioValue, 0, null, null)]
    [InlineData(GoalType.PortfolioProfit, -1, null, null)]
    [InlineData(GoalType.PortfolioReturn, 1, "BTC", null)]
    [InlineData(GoalType.AssetQuantity, 1, null, null)]
    [InlineData(GoalType.AssetAveragePrice, 1, "B TC", null)]
    [InlineData(GoalType.AssetQuote, 1, "BTC", 5)]
    [InlineData(GoalType.PositionValue, 1, null, 0)]
    [InlineData(GoalType.PositionProfit, 1, "BTC", 5)]
    [InlineData(GoalType.PositionReturn, 1, null, null)]
    [InlineData((GoalType)99, 1, null, null)]
    public void RejectsInvalidTypesTargetsAndAssociations(GoalType type, int target, string? symbol, int? position) =>
        Assert.ThrowsAny<ArgumentException>(() => new GoalDraft(type, target, symbol, position).Validate());

    private static GoalEvaluation Evaluate(GoalDraft draft, PortfolioSummary summary,
        IReadOnlyDictionary<string, GoalQuote>? quotes = null) =>
        GoalEvaluator.Evaluate(new FinancialGoal(Guid.Empty, draft, DateTimeOffset.UnixEpoch, false), summary, quotes ?? Quotes);
}
