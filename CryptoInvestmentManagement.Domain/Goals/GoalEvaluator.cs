using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;

namespace CryptoInvestmentManagement.Domain.Goals;

public enum GoalState { InProgress, Achieved, InsufficientData, MissingPosition }
public enum GoalDataQuality { Unavailable, Holdings, Fresh, Cached, Stale }

public sealed record GoalQuote(decimal? PriceUsd, GoalDataQuality Quality, bool IsAmbiguous = false);

public sealed record GoalEvaluation(FinancialGoal Goal, decimal? Current, decimal? Distance, decimal? DistancePercentage,
    decimal? RawProgressPercentage, decimal? VisualProgressPercentage, GoalState State, GoalDataQuality Quality)
{
    public decimal Desired => Goal.Definition.Desired;
    public decimal? AbsoluteDistance => Distance is decimal distance ? Math.Abs(distance) : null;
    public bool UsesStaleQuote => Quality == GoalDataQuality.Stale;
}

public static class GoalEvaluator
{
    public static GoalEvaluation Evaluate(FinancialGoal goal, PortfolioSummary portfolio,
        IReadOnlyDictionary<string, GoalQuote> quotes)
    {
        var definition = goal.Definition.Validate();
        var quality = GoalDataQuality.Holdings;
        decimal? current;
        switch (definition.Scope)
        {
            case GoalScope.Portfolio:
                current = definition.Type switch
                {
                    GoalType.PortfolioValue => portfolio.CurrentValue,
                    GoalType.PortfolioProfit => portfolio.TotalProfit,
                    _ => portfolio.ReturnPercentage
                };
                foreach (var row in portfolio.Positions.Where(row => row.CurrentValue.HasValue))
                    quality = Worse(quality, FindQuote(quotes, row.Symbol)?.Quality ?? GoalDataQuality.Unavailable);
                break;
            case GoalScope.Position:
                var position = portfolio.Positions.FirstOrDefault(row => row.Id == definition.PositionId);
                if (position is null)
                    return Unavailable(goal, GoalState.MissingPosition);
                current = definition.Type switch
                {
                    GoalType.PositionValue => position.CurrentValue,
                    GoalType.PositionProfit => position.UnrealizedProfit,
                    _ => position.ReturnPercentage
                };
                quality = FindQuote(quotes, position.Symbol)?.Quality ?? GoalDataQuality.Unavailable;
                break;
            default:
                var quote = FindQuote(quotes, definition.AssetSymbol);
                if (quote?.IsAmbiguous == true)
                    return Unavailable(goal);
                if (definition.Type == GoalType.AssetQuote)
                {
                    current = quote?.PriceUsd is > 0m ? quote.PriceUsd : null;
                    quality = quote?.Quality ?? GoalDataQuality.Unavailable;
                }
                else
                {
                    var rows = portfolio.Positions.Where(row => MarketPrice.NormalizeSymbol(row.Symbol) == definition.AssetSymbol).ToArray();
                    var quantity = FinancialArithmetic.Sum(rows.Select(row => row.Quantity));
                    var capital = rows.All(row => row.AmountInvested.HasValue)
                        ? FinancialArithmetic.Sum(rows.Select(row => row.AmountInvested!.Value)) : null;
                    current = definition.Type == GoalType.AssetQuantity ? quantity
                        : quantity is > 0m && capital is > 0m
                            ? FinancialArithmetic.DividePositive(capital.Value, quantity.Value) : null;
                }
                break;
        }

        if (current is not decimal value || quality == GoalDataQuality.Unavailable)
            return Unavailable(goal);

        var target = definition.Desired;
        var decreasing = definition.Type == GoalType.AssetAveragePrice;
        var achieved = decreasing ? value <= target : value >= target;
        var distance = decreasing ? Difference(value, target) : Difference(target, value);
        var distancePercentage = FinancialArithmetic.Percentage(distance, target);
        var raw = decreasing ? FinancialArithmetic.Percentage(target, value) : FinancialArithmetic.Percentage(value, target);
        decimal? visual = target == 0m ? null : achieved ? 100m : Math.Clamp(raw.GetValueOrDefault(), 0m, 100m);
        return new GoalEvaluation(goal, value, distance, distancePercentage, raw, visual,
            achieved ? GoalState.Achieved : GoalState.InProgress, quality);
    }

    private static GoalEvaluation Unavailable(FinancialGoal goal, GoalState state = GoalState.InsufficientData) =>
        new(goal, null, null, null, null, null, state, GoalDataQuality.Unavailable);

    private static GoalQuote? FindQuote(IReadOnlyDictionary<string, GoalQuote> quotes, string? symbol) =>
        MarketPrice.NormalizeSymbol(symbol) is { } key && quotes.TryGetValue(key, out var quote) ? quote : null;

    private static GoalDataQuality Worse(GoalDataQuality left, GoalDataQuality right) =>
        left == GoalDataQuality.Unavailable || right == GoalDataQuality.Unavailable
            ? GoalDataQuality.Unavailable : (GoalDataQuality)Math.Max((int)left, (int)right);

    private static decimal? Difference(decimal left, decimal right)
    {
        try { return left - right; }
        catch (OverflowException) { return null; }
    }
}
