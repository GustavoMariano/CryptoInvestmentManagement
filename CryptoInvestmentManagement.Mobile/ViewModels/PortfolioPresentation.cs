using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Mobile.Resources.Localization;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal enum PositionSort { Symbol, Quantity, CurrentValue, Return, Invested, Average, Quote, Profit, AssetWeight, InvestedWeight, Target }
internal enum PortfolioCoverage { Empty, Full, Partial, Unavailable }

internal static class PortfolioPresentation
{
    public static IReadOnlyList<string> AllocationColors { get; } = Array.AsReadOnly(new[]
    {
        "#3B82F6", "#E47327", "#219F77", "#CC5894", "#AE8B18", "#8963DA",
        "#078DA7", "#CF534B", "#788824", "#A47051", "#777D96", "#3E9D44"
    });

    public static PortfolioCoverage Coverage(PortfolioSummary summary) =>
        summary.Positions.Count == 0 ? PortfolioCoverage.Empty :
        summary.CurrentValue.HasValue ? PortfolioCoverage.Full :
        summary.ValuedSubtotal.HasValue ? PortfolioCoverage.Partial : PortfolioCoverage.Unavailable;

    public static IReadOnlyList<AllocationRow> Allocation(PortfolioSnapshot snapshot)
    {
        var inputs = snapshot.Summary.Positions.Where(row => row.CurrentValue is > 0m).Select(row =>
        {
            var symbol = MarketPrice.NormalizeSymbol(row.Symbol) ?? row.Symbol ?? "";
            return new PortfolioAllocationInput(symbol, symbol, row.CurrentValue!.Value);
        });
        return PortfolioAllocation.Divide(inputs, snapshot.Summary.CurrentValue ?? snapshot.Summary.ValuedSubtotal)
            .OrderBy(slice => slice.Identity, StringComparer.Ordinal)
            .Select((slice, index) => new AllocationRow(slice, AllocationColors[index % AllocationColors.Count]))
            .OrderByDescending(row => row.Slice.Value)
            .ToArray();
    }

    public static IEnumerable<PositionValuation> Sort(IEnumerable<PositionValuation> rows, PositionSort sort,
        bool descending, CultureInfo culture)
    {
        return sort == PositionSort.Symbol
            ? Order(row => row.Symbol ?? "", StringComparer.Create(culture, ignoreCase: true))
            : Order(row => sort switch
            {
                PositionSort.Quantity => (decimal?)row.Quantity,
                PositionSort.CurrentValue => row.CurrentValue,
                PositionSort.Return => row.ReturnPercentage,
                PositionSort.Invested => row.AmountInvested,
                PositionSort.Average => row.AveragePurchaseValue,
                PositionSort.Quote => row.UnitPriceUsd,
                PositionSort.Profit => row.UnrealizedProfit,
                PositionSort.AssetWeight => row.AssetWeightPercentage,
                PositionSort.InvestedWeight => row.InvestedWeightPercentage,
                PositionSort.Target => row.TargetProfitPrice == 0m ? null : row.TargetProfitPrice,
                _ => null
            }, Comparer<decimal?>.Default);

        IOrderedEnumerable<PositionValuation> Order<T>(Func<PositionValuation, T> key, IComparer<T> comparer) =>
            (descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer)).ThenBy(row => row.Id);
    }

    public static PositionValuation? Find(PortfolioSnapshot? snapshot, int id) =>
        snapshot?.Summary.Positions.FirstOrDefault(row => row.Id == id);

    public static bool IsOffline(MarketSnapshot market) => market.Failures.Any(failure =>
        failure.Error is MarketError.Timeout or MarketError.Connection or MarketError.Dns);

    public static DateTimeOffset? LatestQuote(PortfolioSnapshot snapshot) =>
        snapshot.Market.Quotes.Values.Max(quote => quote.Price?.RetrievedAtUtc);

    public static string Quote(QuoteStatus status, CultureInfo culture)
    {
        var availability = MobileText.Get("Quote" + status.Availability, culture);
        var detail = status.Error switch
        {
            MarketError.Ambiguous => "QuoteAmbiguous",
            MarketError.MissingPair => "QuoteMissingPair",
            MarketError.ConversionUnavailable => "QuoteConversionUnavailable",
            _ => null
        };
        return detail is null ? availability : $"{availability} · {MobileText.Get(detail, culture)}";
    }

    public static string Money(decimal? amount, CultureInfo culture, bool exact = false) =>
        Format(amount, FinancialNumberKind.Usd, culture, exact);

    public static string Unit(decimal? amount, CultureInfo culture, bool exact = false) =>
        Format(amount, FinancialNumberKind.UnitUsd, culture, exact);

    public static string Quantity(decimal? amount, CultureInfo culture, bool exact = false) =>
        Format(amount, FinancialNumberKind.Quantity, culture, exact);

    private static string Format(decimal? amount, FinancialNumberKind kind, CultureInfo culture, bool exact) =>
        FinancialNumber.Format(amount, kind, culture, exact, fixedConsolidated: true,
            unavailable: MobileText.Get("UnknownValue", culture));

    public static string Percent(decimal? percent, CultureInfo culture, bool compact = true)
    {
        if (percent is not decimal value)
            return MobileText.Get("UnknownValue", culture);

        if (compact && value is not 0m && value > -0.01m && value < 0.01m)
            return (value < 0m ? ">" : "<") + DecimalInput.Format(value < 0m ? -0.01m : 0.01m, culture) + "%";

        return Format(compact ? decimal.Round(value, 2) : value, FinancialNumberKind.Percent, culture, !compact);
    }

    public static string Symbol(PositionValuation row, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(row.Symbol) ? MobileText.Get("UnknownValue", culture) : row.Symbol;

    public static string? WriteMessage(Services.PositionWriteResult result) => result switch
    {
        Services.PositionWriteResult.Missing => "PositionMissing",
        Services.PositionWriteResult.Conflict => "PositionConflict",
        Services.PositionWriteResult.Unavailable => "PositionForegroundRequired",
        Services.PositionWriteResult.Failed => "PositionWriteFailed",
        Services.PositionWriteResult.SavedReloadFailed => "PositionSavedReloadFailed",
        _ => null
    };
}

internal sealed record AllocationRow(PortfolioAllocationSlice Slice, string Color);
