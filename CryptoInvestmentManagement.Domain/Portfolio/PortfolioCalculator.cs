using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Portfolio;

public static class PortfolioCalculator
{
    /// <summary>Values positions with unit prices already expressed in USD. A null quote is unavailable.</summary>
    public static PortfolioSummary Calculate(IEnumerable<(Coin Position, decimal? UnitPriceUsd)> inputs)
    {
        var rows = inputs.Select(input => ValuePosition(input.Position, input.UnitPriceUsd)).ToArray();
        var valuedRows = rows.Where(row => row.CurrentValue.HasValue).ToArray();
        var invested = rows.Any(row => row.AmountInvested <= 0m)
            ? null
            : Sum(rows.Select(row => row.AmountInvested));
        var subtotal = rows.Length > 0 && valuedRows.Length == 0
            ? null
            : Sum(valuedRows.Select(row => row.CurrentValue.GetValueOrDefault()));
        var currentValue = valuedRows.Length == rows.Length ? subtotal : null;
        var profit = currentValue - invested;

        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            rows[index] = row with
            {
                AssetWeightPercentage = FinancialArithmetic.Percentage(row.CurrentValue, currentValue),
                InvestedWeightPercentage = FinancialArithmetic.Percentage(row.AmountInvested, invested)
            };
        }

        return new PortfolioSummary(
            Array.AsReadOnly(rows), invested, currentValue, subtotal, profit,
            FinancialArithmetic.Percentage(profit, invested),
            Sum(rows.Select(row => row.TargetProfitPrice)), valuedRows.Length);
    }

    private static PositionValuation ValuePosition(Coin position, decimal? priceUsd)
    {
        var average = position.AveragePurchaseValue;
        var unitPrice = priceUsd is > 0m ? priceUsd : null;
        var value = unitPrice is decimal price && average.HasValue && !string.IsNullOrWhiteSpace(position.Symbol)
            ? FinancialArithmetic.MultiplyPositive(position.Quantity, price)
            : null;
        var profit = value - position.AmountInvested;

        return new PositionValuation(position.Id, position.Symbol, position.Quantity, position.AmountInvested,
            position.TargetProfitPrice, average, unitPrice, value, profit,
            FinancialArithmetic.Percentage(profit, position.AmountInvested));
    }

    private static decimal? Sum(IEnumerable<decimal> amounts)
    {
        try
        {
            return amounts.Sum();
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
