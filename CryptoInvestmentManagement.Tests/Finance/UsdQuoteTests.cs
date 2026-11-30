using CryptoInvestmentManagement.Domain.Finance;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Finance;

public class UsdQuoteTests
{
    [Fact]
    public void FromUsdt_WithExplicitRate_ValuesInUsd()
    {
        Assert.Equal(98m, UsdQuote.FromUsdt(100m, 0.98m));
    }

    [Theory]
    [InlineData(100, null)]
    [InlineData(100, 0)]
    [InlineData(100, -1)]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    public void FromUsdt_WithoutPositivePriceAndRate_IsUnavailable(int price, int? rate)
    {
        Assert.Null(UsdQuote.FromUsdt(price, rate));
    }

    [Fact]
    public void FromUsdt_WithOverflow_IsUnavailable()
    {
        Assert.Null(UsdQuote.FromUsdt(decimal.MaxValue, 2m));
    }
}
