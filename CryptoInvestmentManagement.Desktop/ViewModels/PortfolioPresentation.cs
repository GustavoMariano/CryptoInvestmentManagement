using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed class PortfolioRow(PositionValuation valuation, QuoteStatus quote, LocalizationSource localization,
    bool isManualOnly = false) : ObservableObject
{
    public int Id => valuation.Id;
    public string Symbol => valuation.Symbol ?? string.Empty;
    public decimal Quantity => valuation.Quantity;
    public decimal? UnitPriceUsd => valuation.UnitPriceUsd;
    public decimal? AveragePurchaseValue => valuation.AveragePurchaseValue;
    public decimal? AmountInvested => valuation.AmountInvested;
    public decimal? AcquiredQuantity => valuation.Acquisition?.AcquiredQuantity;
    public decimal? SoldQuantity => valuation.Acquisition?.SoldQuantity;
    public decimal? HistoricalOutlay => valuation.Acquisition?.OutlayUsd;
    public decimal? KnownRemainingUsd => valuation.Acquisition?.KnownRemainingUsd;
    public string CostStatus => valuation.Acquisition is null ? string.Empty :
        localization[!AmountInvested.HasValue ? valuation.Acquisition is { Estimated: true, KnownRemainingUsd: not null }
                ? "PositionCostPartialEstimated" : "PositionCostUnknown"
            : valuation.Acquisition.Estimated ? "PositionCostEstimated" : "PositionCostCalculated"];
    public decimal? CurrentValue => valuation.CurrentValue;
    public decimal? UnrealizedProfit => valuation.UnrealizedProfit;
    public decimal? ReturnPercentage => valuation.ReturnPercentage;
    public decimal? InvestedWeightPercentage => valuation.InvestedWeightPercentage;
    public decimal? AssetWeightPercentage => valuation.AssetWeightPercentage;
    public decimal? TargetProfitPrice => valuation.TargetProfitPrice == 0m ? null : valuation.TargetProfitPrice;
    public QuoteAvailability QuoteAvailability => quote.Availability;
    public bool IsManualOnly => isManualOnly;
    public DateTimeOffset? QuoteTime => quote.QuotedAtUtc;

    public string QuoteText
    {
        get
        {
            if (IsManualOnly)
                return quote.ManualQuote is not null ? localization["ImportModeManualOnly"]
                    : $"{localization["ImportModeManualOnly"]} · {localization["PortfolioQuoteUnavailable"]}";
            var availability = quote.Availability switch
            {
                QuoteAvailability.Fresh => "PortfolioQuoteFresh",
                QuoteAvailability.Cached => "PortfolioQuoteCached",
                QuoteAvailability.Stale => "PortfolioQuoteStale",
                _ => "PortfolioQuoteUnavailable"
            };
            var detail = quote.Error switch
            {
                MarketError.Ambiguous => "PortfolioQuoteAmbiguous",
                MarketError.MissingPair => "PortfolioQuoteMissing",
                MarketError.ConversionUnavailable => "PortfolioQuoteConversion",
                _ => null
            };
            return detail is null ? localization[availability]
                : quote.Price is null ? localization[detail] : $"{localization[availability]} · {localization[detail]}";
        }
    }

    public string QuoteTooltip => QuoteTime is DateTimeOffset time
        ? $"{QuoteText} · {LatestQuote(localization, time)}" +
          (quote.ManualQuote is { } manual ? $" · {manual.Source}" : "")
        : QuoteText;

    internal static string LatestQuote(LocalizationSource localization, DateTimeOffset time) =>
        string.Format(localization.Culture, localization["PortfolioLastQuote"],
            time.ToLocalTime().ToString("g", localization.Culture));

    internal bool Matches(PositionValuation nextValuation, QuoteStatus nextQuote) =>
        valuation == nextValuation && quote == nextQuote;

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(QuoteText));
        OnPropertyChanged(nameof(QuoteTooltip));
        OnPropertyChanged(nameof(CostStatus));
    }
}

public sealed record PortfolioSlice(string Name, decimal Value, decimal? Percent, int ColorIndex)
{
    internal string Identity { get; init; } = Name;

    internal static string PositionIdentity(int id) => "position:" + id.ToString(CultureInfo.InvariantCulture);
}
