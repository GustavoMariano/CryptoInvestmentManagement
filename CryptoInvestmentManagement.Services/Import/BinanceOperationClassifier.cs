using CryptoInvestmentManagement.Domain.Import;

namespace CryptoInvestmentManagement.Services.Import;

internal static class BinanceOperationClassifier
{
    public static bool IsFiatSettlementAsset(string asset) => asset is "USD" or "BRL";

    public static BinanceOperation Classify(WalletMovement? movement) => movement?.Operation switch
    {
        null => BinanceOperation.InvalidRecord,
        "Internal Transfer" or "Transfer Between Spot Account and Funding Wallet" or "Transfer Between Spot and Funding" or
            "Transfer Between Main Account and Futures Account" or "Transfer Between Spot and UM Futures" => BinanceOperation.Transfer,
        "Funding Fee" or "Realized Profit and Loss" => BinanceOperation.Futures,
        _ when movement.AccountScope == ImportAccountScope.OutOfScope => BinanceOperation.Futures,
        "Transaction Buy" => BinanceOperation.Buy,
        "Transaction Spend" => BinanceOperation.Spend,
        "Transaction Sold" => BinanceOperation.Sold,
        "Transaction Revenue" => BinanceOperation.Revenue,
        "Binance Convert" or "Small Assets Exchange BNB" => BinanceOperation.Convert,
        "Fee" or "Transaction Fee" => BinanceOperation.Fee,
        "Deposit" => BinanceOperation.Deposit,
        "Withdraw" => BinanceOperation.Withdrawal,
        "P2P Trading" => BinanceOperation.P2P,
        "Buy Crypto With Fiat" => BinanceOperation.FiatPurchase,
        "Fiat Withdraw" => BinanceOperation.FiatWithdrawal,
        "Simple Earn Flexible Subscription" or "Simple Earn Locked Subscription" or
            "Simple Earn Flexible Redemption" or "Simple Earn Locked Redemption" => BinanceOperation.EarnPrincipal,
        "Simple Earn Flexible Interest" or "Simple Earn Locked Rewards" => BinanceOperation.EarnYield,
        "Airdrop Assets" or "Distribution" or "Staking Rewards" => BinanceOperation.Reward,
        "Token Swap - Distribution" => BinanceOperation.Migration,
        "Asset Recovery" => BinanceOperation.AssetRecovery,
        _ => BinanceOperation.Unknown
    };
}
