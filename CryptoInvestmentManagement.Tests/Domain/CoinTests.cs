using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Shared;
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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void Validate_WithMissingSymbol_ReportsSymbolError(string? symbol)
    {
        var coin = new Coin(1, symbol, 1m, 10m, 0m);

        Assert.Contains("Symbol", coin.Validate());
    }

    [Theory]
    [InlineData(0, 10, "Quantity")]
    [InlineData(-1, 10, "Quantity")]
    [InlineData(1, 0, "Amount Invested")]
    [InlineData(1, -10, "Amount Invested")]
    public void Validate_WithNonPositiveInput_ReportsField(int quantity, int capital, string field)
    {
        var coin = new Coin(1, "BTC", quantity, capital, 0m);

        Assert.Contains(field, coin.Validate());
        Assert.Null(coin.AveragePurchaseValue);
    }

    [Fact]
    public void Validate_ThroughBaseEntity_ReportsAllInvalidFields()
    {
        BaseEntity entity = new Coin(7, "", 0m, -1m, -14.25m);

        Assert.Equal(7, entity.Id);
        Assert.Contains("Symbol", entity.Validate());
        Assert.Contains("Quantity", entity.Validate());
        Assert.Contains("Amount Invested", entity.Validate());
        Assert.Equal(-14.25m, Assert.IsType<Coin>(entity).TargetProfitPrice);
    }

    [Fact]
    public void Average_WhenUnitCostIsSmall_PreservesPrecision()
    {
        var coin = new Coin(1, "BTC", 10_000_000m, 1m, 0m);

        Assert.Equal(0.0000001m, coin.AveragePurchaseValue);
    }

    [Fact]
    public void Average_WhenCapitalIsLarge_ReturnsExactValue()
    {
        var coin = new Coin(1, "BTC", 0.01m, 1_000_000_000_000m, 0m);

        Assert.Equal(100_000_000_000_000m, coin.AveragePurchaseValue);
    }

    [Fact]
    public void Average_WhenQuantityAndCapitalChange_UsesCurrentValues()
    {
        var coin = new Coin(1, "BTC", 2m, 20m, 4000m);

        Assert.Equal(10m, coin.AveragePurchaseValue);
        coin.AmountInvested = 30m;
        Assert.Equal(15m, coin.AveragePurchaseValue);
        coin.Quantity = 4m;
        Assert.Equal(7.5m, coin.AveragePurchaseValue);
        Assert.Equal(4000m, coin.TargetProfitPrice);
    }

    [Fact]
    public void Average_WhenQuantityIsTinyAndResultFits_ReturnsExactValue()
    {
        var coin = new Coin(1, "BTC", 0.0000000000000000000000000001m, 1m, 0m);

        Assert.Equal(10000000000000000000000000000m, coin.AveragePurchaseValue);
        Assert.Empty(coin.Validate());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Validate_WhenAverageIsOutsideDecimalRange_ReportsError(bool overflow)
    {
        const decimal smallest = 0.0000000000000000000000000001m;
        var coin = new Coin(1, "BTC", overflow ? smallest : 10m, overflow ? 10m : smallest, 0m);

        Assert.Null(coin.AveragePurchaseValue);
        Assert.Contains("Average Purchase Value", coin.Validate());
    }
}
