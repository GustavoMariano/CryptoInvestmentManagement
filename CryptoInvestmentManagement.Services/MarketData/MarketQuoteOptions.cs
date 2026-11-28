namespace CryptoInvestmentManagement.Services.MarketData;

public sealed record MarketQuoteOptions
{
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan QuoteLifetime { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan CatalogLifetime { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan RefreshTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan RequestSpacing { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(3);

    internal void Validate()
    {
        if (RefreshInterval <= TimeSpan.Zero || QuoteLifetime <= TimeSpan.Zero || CatalogLifetime <= TimeSpan.Zero ||
            RequestTimeout <= TimeSpan.Zero || RefreshTimeout <= TimeSpan.Zero ||
            RequestSpacing < TimeSpan.Zero || MaxRetryDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MarketQuoteOptions), "Use positive market intervals and timeouts.");
    }
}
