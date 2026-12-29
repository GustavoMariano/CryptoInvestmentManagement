using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Portfolio;

public static class PortfolioCalculator
{
    /// <summary>Values positions with unit prices already expressed in USD. A null quote is unavailable.</summary>
    public static PortfolioSummary Calculate(IEnumerable<(Coin Position, decimal? UnitPriceUsd)> inputs) =>
        Consolidate(inputs.Select(input => ValuePosition(input.Position.Id, input.Position.Symbol,
            input.Position.Quantity, input.Position.AmountInvested, input.Position.TargetProfitPrice, input.UnitPriceUsd,
            input.Position.AveragePurchaseValue, hypothetical: false) with { Acquisition = input.Position.Acquisition }));

    internal static PositionValuation ValueScenario(int id, string? symbol, decimal quantity, decimal? investedUsd, decimal? unitPriceUsd) =>
        ValuePosition(id, symbol, quantity, investedUsd, 0m, unitPriceUsd,
            Coin.CalculateAveragePurchaseValue(quantity, investedUsd), hypothetical: true);

    internal static PortfolioSummary Consolidate(IEnumerable<PositionValuation> positions)
    {
        var rows = positions.ToArray();
        var valuedRows = rows.Where(row => row.CurrentValue.HasValue).ToArray();
        var costRows = rows.Where(row => row.AmountInvested is >= 0m).ToArray();
        var matchedRows = valuedRows.Where(row => row.AmountInvested is >= 0m).ToArray();
        var availableCapital = costRows.Length == 0 && rows.Length > 0
            ? null : FinancialArithmetic.Sum(costRows.Select(row => row.AmountInvested!.Value));
        bool hasPerformanceBase = matchedRows.Length > 0 || rows.Length == 0;
        var matchedCapital = hasPerformanceBase
            ? FinancialArithmetic.Sum(matchedRows.Select(row => row.AmountInvested!.Value)) : null;
        var matchedProfit = hasPerformanceBase
            ? FinancialArithmetic.Sum(matchedRows.Select(row => row.CurrentValue!.Value - row.AmountInvested!.Value)) : null;
        var invested = rows.Any(row => row.AmountInvested is not > 0m)
            ? null
            : FinancialArithmetic.Sum(rows.Select(row => row.AmountInvested!.Value));
        var subtotal = rows.Length > 0 && valuedRows.Length == 0
            ? null
            : FinancialArithmetic.Sum(valuedRows.Select(row => row.CurrentValue.GetValueOrDefault()));
        var currentValue = valuedRows.Length == rows.Length ? subtotal : null;
        var profit = currentValue - invested;

        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            rows[index] = row with
            {
                AssetWeightPercentage = FinancialArithmetic.Percentage(row.CurrentValue, currentValue),
                InvestedWeightPercentage = row.AmountInvested is >= 0m
                    ? FinancialArithmetic.Percentage(row.AmountInvested, availableCapital)
                    : null
            };
        }

        return new PortfolioSummary(
            Array.AsReadOnly(rows), invested, currentValue, subtotal, profit,
            FinancialArithmetic.Percentage(profit, invested),
            FinancialArithmetic.Sum(rows.Select(row => row.TargetProfitPrice)), valuedRows.Length)
        {
            Consolidated = new(availableCapital, subtotal, matchedProfit,
                FinancialArithmetic.Percentage(matchedProfit, matchedCapital), costRows.Length, matchedRows.Length,
                costRows.Any(row => row.Acquisition?.Estimated == true))
        };
    }

    private static PositionValuation ValuePosition(int id, string? symbol, decimal quantity, decimal? investedUsd,
        decimal legacyTarget, decimal? priceUsd, decimal? average, bool hypothetical)
    {
        var unitPrice = priceUsd is > 0m || (hypothetical && priceUsd == 0m) ? priceUsd : null;
        var value = unitPrice is decimal price && quantity > 0m && investedUsd is null or >= 0m &&
            (hypothetical || !string.IsNullOrWhiteSpace(symbol))
            ? price == 0m ? 0m : FinancialArithmetic.MultiplyPositive(quantity, price)
            : null;
        var profit = value - investedUsd;

        return new PositionValuation(id, symbol, quantity, investedUsd, legacyTarget, average, unitPrice, value, profit,
            FinancialArithmetic.Percentage(profit, investedUsd));
    }

}
