using CryptoInvestmentManagement.Domain.Shared;

namespace CryptoInvestmentManagement.Domain.Coins;

public class Coin : BaseEntity
{
    public string Symbol { get; set; }
    public decimal Quantity { get; set; }
    public decimal AmountInvested { get; set; }
    public string Exchange { get; set; }

    public decimal PortfolioPercentage { get; set; }
    public decimal AveragePurchaseValue { get; set; }
    public decimal CurrentValueUsd { get; set; }
    public decimal ProfitValue { get; set; }
    public decimal ProfitPercentage { get; set; }

    public Coin(int id, string symbol, decimal quantity, decimal amountInvested, string exchange)
    {
        Id = id;
        Symbol = symbol;
        Quantity = quantity;
        AmountInvested = amountInvested;
        Exchange = exchange;

        if (AmountInvested > 0 && Quantity > 0)
        {
            AveragePurchaseValue = AmountInvested / (decimal)Quantity;
            if (AveragePurchaseValue < 1)
                AveragePurchaseValue = Math.Round(AveragePurchaseValue, 6, MidpointRounding.AwayFromZero);
        }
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

        if (string.IsNullOrEmpty(Exchange))
            validation += "Select an exchange.";

        return validation;
    }
}
