using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Features;

namespace CryptoInvestmentManagement.Services.CoinModule;

public class CoinAppService
{
    private CoinORM _repository;

    public CoinAppService()
    {
        _repository = new(new());
    }

    public bool InsertCoin(Coin coin)
    {
        return _repository.Insert(coin);
    }

    public bool UpdateCoin(int id, Coin coin)
    {
        return _repository.Update(id, coin);
    }

    public bool DeleteCoin(int id)
    {
        return _repository.Delete(id);
    }

    public List<Coin> GetAllCoins()
    {
        return _repository.GetAllCoins();
    }

    public Coin? GetCoinById(int id)
    {
        return _repository.GetById(id);
    }
}
