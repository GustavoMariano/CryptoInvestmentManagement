using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Portfolio;

public sealed record PortfolioAllocationInput(string Identity, string Symbol, decimal Value);

public sealed record PortfolioAllocationSlice(string Identity, string Symbol, decimal Value, decimal? Percentage);

public static class PortfolioAllocation
{
    // The caller supplies identities resolved for the same valuation and its own valued subtotal.
    public static IReadOnlyList<PortfolioAllocationSlice> Divide(
        IEnumerable<PortfolioAllocationInput> valuedPositions, decimal? valuedTotal)
    {
        if (valuedTotal is not > 0m)
            return [];

        var slices = new List<PortfolioAllocationSlice>();
        foreach (var group in valuedPositions.GroupBy(position => position.Identity, StringComparer.Ordinal))
        {
            if (FinancialArithmetic.Sum(group.Select(position => position.Value)) is not decimal value || value <= 0m)
                continue;

            slices.Add(new PortfolioAllocationSlice(group.Key, group.First().Symbol, value,
                FinancialArithmetic.Percentage(value, valuedTotal)));
        }

        return slices.AsReadOnly();
    }
}
