using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Services.Goals;

public sealed class FinancialGoalService(GoalStore store)
{
    public FinancialGoal Create(GoalDraft draft) => store.Create(draft);
    public IReadOnlyList<FinancialGoal> GetAll() => store.GetAll();
    public FinancialGoal? Get(Guid id) => store.Get(id);
    public FinancialGoal? Update(Guid id, GoalDraft draft) => store.Update(id, draft);
    public bool Delete(Guid id) => store.Delete(id);

    public static IReadOnlyList<GoalEvaluation> Evaluate(IEnumerable<FinancialGoal> goals, PortfolioSnapshot snapshot)
    {
        var references = new Dictionary<string, QuoteStatus>(snapshot.Market.EarlierQuotes, StringComparer.Ordinal);
        foreach (var (symbol, quote) in snapshot.Market.Quotes)
            references[symbol] = quote;
        var quotes = references.ToDictionary(pair => pair.Key, pair =>
            new GoalQuote(pair.Value.PriceUsd, pair.Value.Availability switch
            {
                QuoteAvailability.Fresh => GoalDataQuality.Fresh,
                QuoteAvailability.Cached or QuoteAvailability.Manual => GoalDataQuality.Cached,
                QuoteAvailability.Stale => GoalDataQuality.Stale,
                _ => GoalDataQuality.Unavailable
            }, pair.Value.Error == MarketError.Ambiguous), StringComparer.Ordinal);

        return Array.AsReadOnly(goals.Select(goal => GoalEvaluator.Evaluate(goal, snapshot.Summary, quotes)).ToArray());
    }
}
