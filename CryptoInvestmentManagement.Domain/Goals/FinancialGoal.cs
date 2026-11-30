using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Goals;

public enum GoalType
{
    PortfolioValue = 1, PortfolioProfit, PortfolioReturn,
    AssetQuantity, AssetAveragePrice, AssetQuote,
    PositionValue, PositionProfit, PositionReturn
}

public enum GoalScope { Portfolio, Asset, Position }

public sealed record GoalDraft(GoalType Type, decimal Desired, string? AssetSymbol = null, int? PositionId = null,
    string? Name = null)
{
    public GoalScope Scope => Type switch
    {
        GoalType.PortfolioValue or GoalType.PortfolioProfit or GoalType.PortfolioReturn => GoalScope.Portfolio,
        GoalType.AssetQuantity or GoalType.AssetAveragePrice or GoalType.AssetQuote => GoalScope.Asset,
        GoalType.PositionValue or GoalType.PositionProfit or GoalType.PositionReturn => GoalScope.Position,
        _ => throw new ArgumentOutOfRangeException(nameof(Type))
    };

    public GoalDraft Validate()
    {
        var allowsZero = Type is GoalType.PortfolioProfit or GoalType.PortfolioReturn or GoalType.PositionProfit or GoalType.PositionReturn;
        if (Desired < 0m || (Desired == 0m && !allowsZero))
            throw new ArgumentOutOfRangeException(nameof(Desired), "Enter a valid nonnegative target for this goal type.");

        var symbol = AssetSymbol is null ? null : MarketPrice.NormalizeSymbol(AssetSymbol);
        if ((Scope == GoalScope.Asset ? symbol is null : AssetSymbol is not null) ||
            (Scope == GoalScope.Position ? PositionId is null or <= 0 : PositionId is not null))
            throw new ArgumentException("The goal association must match its scope.");

        return this with { AssetSymbol = symbol, Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim() };
    }
}

public sealed record FinancialGoal(Guid Id, GoalDraft Definition, DateTimeOffset CreatedAtUtc, bool IsLegacy);
