using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Services.Portfolio;

public sealed class PortfolioSnapshot
{
    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, MarketSnapshot market)
        : this(positions, PortfolioCalculator.Calculate(positions.Select(position =>
            (position, market.ForSymbol(position.Symbol).Price?.Price))), market)
    {
    }

    internal PortfolioSnapshot(IReadOnlyList<Coin> positions, PortfolioSummary summary, MarketSnapshot market)
    {
        Positions = positions;
        Summary = summary;
        Market = market;
    }

    internal IReadOnlyList<Coin> Positions { get; }
    internal IEnumerable<string?> Symbols => Positions.Select(position => position.Symbol);

    public PortfolioSummary Summary { get; }
    public MarketSnapshot Market { get; }
    public bool HasStalePrices => Summary.Positions.Any(position =>
        Market.ForSymbol(position.Symbol).Availability == QuoteAvailability.Stale);

    public IReadOnlyList<PortfolioSimulationPosition> GetSimulationPositions() =>
        Array.AsReadOnly(Summary.Positions.Select(position =>
        {
            var quote = Market.ForSymbol(position.Symbol);
            var resolvedAsset = quote.Error != MarketError.Ambiguous ? quote.Price?.Pair : null;
            return new PortfolioSimulationPosition(position.Id, position.Symbol,
                new PositionAmounts(position.Quantity, position.AmountInvested), position.UnitPriceUsd, resolvedAsset);
        }).ToArray());
}

public sealed class PortfolioService(CoinAppService coins, MarketQuoteService market)
{
    public PortfolioSnapshot Load()
    {
        var positions = coins.GetAllCoins().AsReadOnly();
        return new PortfolioSnapshot(positions, market.ReadCached(positions.Select(position => position.Symbol)));
    }

    public async Task<PortfolioSnapshot> RefreshAsync(PortfolioSnapshot snapshot, CancellationToken cancellation = default)
    {
        var quotes = await market.RefreshAsync(snapshot.Symbols, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new PortfolioSnapshot(snapshot.Positions, quotes);
    }

    public PortfolioSnapshot Reassess(PortfolioSnapshot snapshot)
    {
        var quotes = market.Reassess(snapshot.Market);
        return ReferenceEquals(snapshot.Market, quotes) ? snapshot
            : new PortfolioSnapshot(snapshot.Positions, snapshot.Summary, quotes);
    }
}
