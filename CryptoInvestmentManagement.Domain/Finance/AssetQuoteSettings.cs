namespace CryptoInvestmentManagement.Domain.Finance;

public enum AssetQuoteMode { Automatic, ManualOnly }

public sealed record ManualUsdQuote(decimal PriceUsd, DateTimeOffset QuotedAtUtc, string Source)
{
    public ManualUsdQuote Validate()
    {
        if (PriceUsd <= 0m || QuotedAtUtc <= DateTimeOffset.MinValue || QuotedAtUtc.Offset != TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(Source) || Source.Length > 512 || Source.Any(char.IsControl))
            throw new ArgumentException("Provide a positive USD quote, UTC date and local provenance.");
        return this with { Source = Source.Trim() };
    }
}

public sealed record AssetQuoteSettings(string Symbol, AssetQuoteMode Mode, ManualUsdQuote? ManualQuote);
