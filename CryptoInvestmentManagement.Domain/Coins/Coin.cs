using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Shared;

namespace CryptoInvestmentManagement.Domain.Coins;

public class Coin : BaseEntity
{
    public string? Symbol { get; set; }
    public decimal Quantity { get; set; }
    public decimal? AmountInvested { get; set; }
    public decimal TargetProfitPrice { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public PositionAcquisition? Acquisition { get; init; }

    public decimal? AveragePurchaseValue => CalculateAveragePurchaseValue(Quantity, AmountInvested);

    public static decimal? CalculateAveragePurchaseValue(decimal quantity, decimal? investedAmountUsd) =>
        investedAmountUsd is decimal capital ? FinancialArithmetic.DividePositive(capital, quantity) : null;

    public static decimal? CalculateInvestedAmount(decimal quantity, decimal averagePriceUsd) =>
        quantity > 0m && averagePriceUsd > 0m ? FinancialArithmetic.MultiplyPositive(quantity, averagePriceUsd) : null;

    public static decimal? CalculateQuantity(decimal investedAmountUsd, decimal averagePriceUsd) =>
        FinancialArithmetic.DividePositive(investedAmountUsd, averagePriceUsd);

    public Coin(int id, string? symbol, decimal quantity, decimal? amountInvested, decimal targetProfitPrice)
    {
        Id = id;
        Symbol = symbol;
        Quantity = quantity;
        AmountInvested = amountInvested;
        TargetProfitPrice = targetProfitPrice;
    }

    public override string Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Symbol))
            errors.Add("Enter a valid Symbol.");

        if (Quantity <= 0m)
            errors.Add("The Quantity must be greater than zero.");

        if (AmountInvested <= 0m)
            errors.Add("The Amount Invested must be greater than zero.");

        if (Quantity > 0m && AmountInvested > 0m && AveragePurchaseValue is null)
            errors.Add("The Average Purchase Value is outside the supported decimal range.");

        return string.Join(Environment.NewLine, errors);
    }
}
