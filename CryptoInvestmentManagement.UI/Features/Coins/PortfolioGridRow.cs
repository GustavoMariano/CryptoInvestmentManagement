using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.UI;

internal sealed record PortfolioGridRow(PositionValuation Position, QuoteStatus Quote)
{
    public int Id => Position.Id;
    public string? Symbol => Position.Symbol;
    public decimal Quantity => Position.Quantity;
    public decimal? InvestedWeightPercentage => Position.InvestedWeightPercentage;
    public decimal? ReturnPercentage => Position.ReturnPercentage;
    public decimal? UnitPrice => Position.UnitPriceUsd;
    public decimal? AveragePurchaseValue => Position.AveragePurchaseValue;
    public decimal AmountInvested => Position.AmountInvested;
    public decimal TargetProfitPrice => Position.TargetProfitPrice;
    public decimal? CurrentValue => Position.CurrentValue;
    public decimal? UnrealizedProfit => Position.UnrealizedProfit;

    public string QuoteState => Quote.Price is not null ? Quote.Availability.ToString() : Quote.Error switch
    {
        MarketError.Ambiguous => "Ambiguous Binance pair",
        MarketError.MissingPair => "No Binance pair",
        MarketError.ConversionUnavailable => "USD rate unavailable",
        _ => "Unavailable"
    };

    public string QuoteDetail
    {
        get
        {
            if (Quote.Price is not { } price)
                return QuoteState;
            var time = $"Binance {price.Pair} · Retrieved {price.RetrievedAtUtc.LocalDateTime:g}";
            if (price.UsdPerUsdt is decimal rate)
                time += $" · {price.ConversionPair} at {DecimalInput.Format(rate, CultureInfo.CurrentCulture)} USD per USDT";
            return time;
        }
    }
}
