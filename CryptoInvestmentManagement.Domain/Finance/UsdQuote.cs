namespace CryptoInvestmentManagement.Domain.Finance;

public static class UsdQuote
{
    public static decimal? FromUsdt(decimal priceInUsdt, decimal? usdPerUsdt) =>
        priceInUsdt > 0m && usdPerUsdt is > 0m
            ? FinancialArithmetic.MultiplyPositive(priceInUsdt, usdPerUsdt.Value)
            : null;
}
