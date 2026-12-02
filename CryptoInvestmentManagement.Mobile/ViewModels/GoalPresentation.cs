using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal static class GoalPresentation
{
    public static FinancialNumberKind AmountKind(GoalType type) => type switch
    {
        GoalType.AssetQuantity => FinancialNumberKind.Quantity,
        GoalType.AssetAveragePrice or GoalType.AssetQuote => FinancialNumberKind.UnitUsd,
        GoalType.PortfolioReturn or GoalType.PositionReturn => FinancialNumberKind.Percent,
        _ => FinancialNumberKind.Usd
    };

    public static string Quality(GoalEvaluation evaluation, PortfolioSummary? summary) =>
        evaluation.Goal.Definition.Scope == GoalScope.Portfolio && summary is not null &&
            HistoryEvaluation.Coverage(summary) == HistoryCoverage.Partial
            ? "FinanceCoveragePartial" : "GoalQuality" + evaluation.Quality;

    public static (GoalDraft? Draft, string? Error) ReadDraft(GoalType type, string? amount, string? symbol,
        int? positionId, string? name, CultureInfo culture)
    {
        if (!DecimalInput.TryParse(amount, culture, out var desired))
            return (null, "GoalInvalidAmount");

        try
        {
            return (new GoalDraft(type, desired, symbol, positionId, name).Validate(), null);
        }
        catch (ArgumentOutOfRangeException)
        {
            return (null, "GoalInvalidAmount");
        }
        catch (ArgumentException)
        {
            return (null, new GoalDraft(type, desired).Scope == GoalScope.Position ? "GoalInvalidPosition" : "GoalInvalidAsset");
        }
    }
}
