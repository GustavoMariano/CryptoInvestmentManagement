namespace CryptoInvestmentManagement.Services.MarketData;

public enum MarketSupport { Unknown, Supported, Unsupported }

public enum MarketSupportEvidence
{
    None, ProviderCatalog, CachedQuote, AmbiguousCatalog, AmbiguousQuote, ConversionUnverified
}

public readonly record struct LocalMarketSupport(MarketSupport Availability, MarketSupportEvidence Evidence);
