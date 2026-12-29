namespace CryptoInvestmentManagement.Domain.Import;

public enum ImportAccountScope
{
    SpotEligible,
    PendingReview,
    OutOfScope
}

public sealed record WalletMovement(
    DateTimeOffset OccurredAt,
    string Account,
    ImportAccountScope AccountScope,
    string Operation,
    string Asset,
    decimal Change,
    string ChangeText,
    string Remark)
{
    public override string ToString() => nameof(WalletMovement);
}
