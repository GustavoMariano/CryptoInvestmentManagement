using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.SimulationPresentation;

internal static class SimulatorFormPolicy
{
    private static readonly string[] Holdings = ["SimQuantity", "SimInvested"];

    // The front ends retain their existing enum types. Both use these same names for the form choices.
    internal static TAlternative[] Alternatives<TAlternative>(string tool) where TAlternative : struct, Enum
    {
        string[] names = tool switch
        {
            "ProfitTarget" => ["Usd", "Percent"],
            "PartialSale" => ["Quantity", "Percent"],
            "Projection" => ["General", "PerAsset"],
            _ => []
        };
        return names.Select(Enum.Parse<TAlternative>).ToArray();
    }

    internal static string[] FieldKeys(string tool, string alternative) => tool switch
    {
        "Contribution" => [.. Holdings, "SimPurchasePrice", "SimContribution"],
        "TargetAverage" => [.. Holdings, "SimPurchasePrice", "SimDesiredAverage"],
        "FutureValue" => [.. Holdings, "SimFuturePrice", "SimReference"],
        "ProfitTarget" => [.. Holdings, alternative == "Percent" ? "SimDesiredReturn" : "SimDesiredProfit"],
        "PartialSale" => [.. Holdings, "SimSalePrice", alternative == "Percent" ? "SimSoldPercent" : "SimSoldQuantity"],
        "BreakEven" => [.. Holdings, "SimReference"],
        "Projection" when alternative == "General" => ["SimChange"],
        _ => []
    };

    internal static decimal? ParseNumber(string? input, bool optional, Func<Exception> invalid)
    {
        if (optional && string.IsNullOrWhiteSpace(input))
            return null;
        if (!DecimalInput.TryParseUser(input, out var parsed))
            throw invalid();
        return parsed;
    }
}
