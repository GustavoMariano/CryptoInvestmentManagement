using CryptoInvestmentManagement.Domain.Coins;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Domain;

public class CoinTests
{
    [Fact]
    public void Constructor_WithValidPosition_PreservesValuesAndCalculatesAveragePurchaseValue()
    {
        const int id = 7;
        const string symbol = "BTC";
        const decimal quantity = 0.05m;
        const decimal amountInvested = 4000m;
        const decimal legacyTarget = 5000m;

        var coin = new Coin(id, symbol, quantity, amountInvested, legacyTarget);

        Assert.Equal(id, coin.Id);
        Assert.Equal(symbol, coin.Symbol);
        Assert.Equal(quantity, coin.Quantity);
        Assert.Equal(amountInvested, coin.AmountInvested);
        Assert.Equal(legacyTarget, coin.TargetProfitPrice);
        Assert.Equal(80000m, coin.AveragePurchaseValue);
        Assert.Empty(coin.Validate());
    }
}
