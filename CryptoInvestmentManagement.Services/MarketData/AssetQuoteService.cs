using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Storage;

namespace CryptoInvestmentManagement.Services.MarketData;

public sealed class AssetQuoteService(WalletDatabase wallet, MarketQuoteService market)
{
    public IReadOnlyList<AssetQuoteSettings> ReadAll() => wallet.WithFeatures(write: false,
        (connection, transaction) => (IReadOnlyList<AssetQuoteSettings>)WalletImportSchema.ReadQuotes(connection, transaction));

    /// <summary>Authorize every affected position. Null releases the manual override.</summary>
    public AssetQuoteSettings SetManual(string symbol, ManualUsdQuote? quote, IReadOnlyCollection<int> authorizedPositions) =>
        Change(symbol, authorizedPositions, current => new(current.Symbol,
            quote is null ? AssetQuoteMode.Automatic : AssetQuoteMode.ManualOnly, quote?.Validate()));

    public AssetQuoteSettings ReactivateAutomatic(string symbol, IReadOnlyCollection<int> authorizedPositions, bool confirmed)
    {
        if (!confirmed)
            throw new UnauthorizedAccessException("Explicit authorization is required to enable automatic quotes.");
        return Change(symbol, authorizedPositions, current =>
        {
            if (market.ReadLocalSupport([current.Symbol]).GetValueOrDefault(current.Symbol).Availability != MarketSupport.Supported)
                throw new InvalidOperationException("Automatic quotes require verified provider support.");
            return current with { Mode = AssetQuoteMode.Automatic };
        });
    }

    private AssetQuoteSettings Change(string symbol, IReadOnlyCollection<int> authorizedPositions,
        Func<AssetQuoteSettings, AssetQuoteSettings> update)
    {
        string key = MarketPrice.NormalizeSymbol(symbol) ?? throw new ArgumentException("Invalid asset symbol.", nameof(symbol));
        ArgumentNullException.ThrowIfNull(authorizedPositions);
        var authorized = authorizedPositions.ToHashSet();
        using var access = wallet.AcquireAccess();
        return wallet.WithFeatures(write: true, (connection, transaction, layout) =>
        {
            var actual = WalletSchema.ReadPositions(connection, transaction, layout)
                .Where(position => MarketPrice.NormalizeSymbol(position.Symbol) == key)
                .Select(position => position.Id).ToHashSet();
            if (actual.Count == 0 || authorized.Count != authorizedPositions.Count || !actual.SetEquals(authorized))
                throw new UnauthorizedAccessException("Authorize all current positions for the asset.");
            var current = WalletImportSchema.ReadQuotes(connection, transaction).FirstOrDefault(quote => quote.Symbol == key)
                ?? new AssetQuoteSettings(key, AssetQuoteMode.Automatic, null);
            var after = update(current);
            if (after != current)
            {
                WalletImportSchema.WriteQuote(connection, transaction, after);
                WalletDatabase.AdvanceRevision(access);
            }
            return after;
        });
    }
}
