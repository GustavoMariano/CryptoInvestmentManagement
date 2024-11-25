using CryptoInvestmentManagement.Domain.Shared;

namespace CryptoInvestmentManagement.Domain.Coins;

public class Coin : BaseEntity
{
    public string Symbol { get; set; }
    public decimal Quantity { get; set; }
    public decimal AmountInvested { get; set; }

    public decimal PortfolioPercentage { get; set; }
    public decimal AveragePurchaseValue { get; set; }
    public decimal CurrentValueUsd { get; set; }
    public decimal ProfitValue { get; set; }
    public decimal ProfitPercentage { get; set; }

    public Coin(int id, string symbol, decimal quantity, decimal amountInvested)
    {
        Id = id;
        Symbol = symbol;
        Quantity = quantity;
        AmountInvested = amountInvested;
        if(AmountInvested > 0 && Quantity > 0) AveragePurchaseValue = AmountInvested / (decimal)Quantity;
    }

    public override string Validate()
    {
        string validation = "";

        if (string.IsNullOrEmpty(Symbol))
            validation += "Enter a valid Symbol.";

        if (Quantity <= 0)
            validation += "The Quantity must be greater than zero.";

        if (AmountInvested <= 0)
            validation += "The Amount Invested must be greater than zero.";

        return validation;
    }
}
