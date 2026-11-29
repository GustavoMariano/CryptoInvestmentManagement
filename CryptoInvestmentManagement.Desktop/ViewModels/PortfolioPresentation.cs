using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed class PortfolioRow(PositionValuation valuation, QuoteStatus quote, LocalizationSource localization) : ObservableObject
{
    public int Id => valuation.Id;
    public string Symbol => valuation.Symbol ?? string.Empty;
    public decimal Quantity => valuation.Quantity;
    public decimal? UnitPriceUsd => valuation.UnitPriceUsd;
    public decimal? AveragePurchaseValue => valuation.AveragePurchaseValue;
    public decimal AmountInvested => valuation.AmountInvested;
    public decimal? CurrentValue => valuation.CurrentValue;
    public decimal? UnrealizedProfit => valuation.UnrealizedProfit;
    public decimal? ReturnPercentage => valuation.ReturnPercentage;
    public decimal? InvestedWeightPercentage => valuation.InvestedWeightPercentage;
    public decimal? AssetWeightPercentage => valuation.AssetWeightPercentage;
    public decimal? TargetProfitPrice => valuation.TargetProfitPrice == 0m ? null : valuation.TargetProfitPrice;
    public QuoteAvailability QuoteAvailability => quote.Availability;
    public DateTimeOffset? QuoteTime => quote.Price?.RetrievedAtUtc;

    public string QuoteText
    {
        get
        {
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
        ? $"{QuoteText} · {LatestQuote(localization, time)}"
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
    }
}

public sealed record PortfolioSlice(string Name, decimal Value, decimal? Percent, int ColorIndex)
{
    internal const int PaletteSize = 12;
    internal string Identity { get; init; } = Name;

    // The ordinal hash is stable across process starts and independent of display or sort order.
    internal static int ColorFor(string identity)
    {
        const uint basis = 2166136261;
        const uint prime = 16777619;
        var hash = basis;
        foreach (var character in identity)
            hash = unchecked((hash ^ character) * prime);
        return (int)(hash % PaletteSize);
    }

    internal static string PositionIdentity(int id) => "position:" + id.ToString(CultureInfo.InvariantCulture);
}
