using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Services.CoinModule;

public sealed class CoinAppService(CoinORM repository)
{
    public bool InsertCoin(Coin coin) => repository.Insert(coin);

    public bool InsertCoin(Coin coin, PortfolioSnapshot expected) => repository.Insert(coin, expected.Revision);

    public bool UpdateCoin(int id, Coin coin) => repository.Update(id, coin);

    public bool UpdateCoin(int id, Coin coin, PortfolioSnapshot expected) => repository.Update(id, coin, expected.Revision);

    public bool DeleteCoin(int id) => repository.Delete(id);

    public bool DeleteCoin(int id, PortfolioSnapshot expected) => repository.Delete(id, expected.Revision);

    public List<Coin> GetAllCoins() => repository.GetAllCoins();

    internal (List<Coin> Positions, WalletRevision Revision) ReadPositions() => repository.ReadPositions();

    internal (IReadOnlyList<Coin> Positions, WalletRevision Revision, IReadOnlyList<AssetQuoteSettings> Quotes) ReadPortfolioState() =>
        repository.ReadPortfolioState();

    internal bool IsCurrent(WalletRevision revision) => repository.IsCurrent(revision);

    public Coin? GetCoinById(int id) => repository.GetById(id);
}
