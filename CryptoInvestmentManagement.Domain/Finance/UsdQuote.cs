namespace CryptoInvestmentManagement.Domain.Finance;

public static class UsdQuote
{
    public static decimal? FromUsdt(decimal priceInUsdt, decimal? usdPerUsdt) =>
        priceInUsdt > 0m && usdPerUsdt is > 0m
            ? FinancialArithmetic.MultiplyPositive(priceInUsdt, usdPerUsdt.Value)
            : null;

    public static decimal? InvertUsdtPerUsd(decimal usdtPerUsd) =>
        usdtPerUsd > 0m ? FinancialArithmetic.DividePositive(1m, usdtPerUsd) : null;
}
