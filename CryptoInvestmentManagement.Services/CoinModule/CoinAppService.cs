using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;

namespace CryptoInvestmentManagement.Services.CoinModule;

public sealed class CoinAppService(CoinORM repository)
{
    public bool InsertCoin(Coin coin) => repository.Insert(coin);

    public bool UpdateCoin(int id, Coin coin) => repository.Update(id, coin);

    public bool DeleteCoin(int id) => repository.Delete(id);

    public List<Coin> GetAllCoins() => repository.GetAllCoins();

    internal (List<Coin> Positions, WalletRevision Revision) ReadPositions() => repository.ReadPositions();

    internal bool IsCurrent(WalletRevision revision) => repository.IsCurrent(revision);

    public Coin? GetCoinById(int id) => repository.GetById(id);
}
