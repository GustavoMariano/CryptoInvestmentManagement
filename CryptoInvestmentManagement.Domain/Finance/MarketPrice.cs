namespace CryptoInvestmentManagement.Domain.Finance;

public sealed record MarketPrice(string Symbol, string Pair, decimal Price, DateTimeOffset RequestedAtUtc,
    DateTimeOffset RetrievedAtUtc, string? ConversionPair = null, decimal? UsdPerUsdt = null)
{
    public bool IsValid =>
        Symbol is not null && Pair is not null &&
        NormalizeSymbol(Symbol) == Symbol && NormalizeSymbol(Pair) == Pair && Price > 0m &&
        RequestedAtUtc.Offset == TimeSpan.Zero && RetrievedAtUtc.Offset == TimeSpan.Zero &&
        RequestedAtUtc > DateTimeOffset.MinValue && RequestedAtUtc <= RetrievedAtUtc &&
        (ConversionPair is null ? UsdPerUsdt is null : NormalizeSymbol(ConversionPair) == ConversionPair && UsdPerUsdt is > 0m);

    public static string? NormalizeSymbol(string? symbol)
    {
        var trimmed = symbol?.Trim();
        return trimmed is { Length: > 0 and <= 128 } &&
            !trimmed.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            ? trimmed.ToUpperInvariant() : null;
    }
}
