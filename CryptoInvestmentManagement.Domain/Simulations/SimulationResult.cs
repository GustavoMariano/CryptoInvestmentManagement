using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Domain.Simulations;

public enum SimulationStatus { Valid, InvalidInput, Impossible, PrecisionLimit }

/// <summary>A valid outcome may have unavailable optional fields. A portfolio reports coverage for each scenario.</summary>
public sealed class SimulationResult<T> where T : class
{
    private SimulationResult(SimulationStatus status, T? value, string? message, string? parameter)
    {
        Status = status;
        Value = value;
        Message = message;
        Parameter = parameter;
    }

    public SimulationStatus Status { get; }
    public T? Value { get; }
    public string? Message { get; }
    public string? Parameter { get; }

    internal static SimulationResult<T> Valid(T value) => new(SimulationStatus.Valid, value, null, null);
    internal static SimulationResult<T> Invalid(string parameter, string message) =>
        new(SimulationStatus.InvalidInput, null, message, parameter);
    internal static SimulationResult<T> Impossible(string message) =>
        new(SimulationStatus.Impossible, null, message, null);
    internal static SimulationResult<T> PrecisionLimit() =>
        new(SimulationStatus.PrecisionLimit, null, "One or more results exceed the supported decimal precision or range.", null);
}

public readonly record struct PositionAmounts(decimal Quantity, decimal? InvestedUsd)
{
    internal bool IsPositive => Quantity > 0m && InvestedUsd > 0m;
    internal bool CanValue => Quantity > 0m && InvestedUsd is not <= 0m;
    internal decimal? AverageUsd => InvestedUsd is decimal amount ? FinancialArithmetic.DividePositive(amount, Quantity) : null;

    internal SimulationResult<T> Invalid<T>() where T : class =>
        Quantity <= 0m
            ? SimulationResult<T>.Invalid(nameof(Quantity), "Quantity must be greater than zero.")
            : SimulationResult<T>.Invalid(nameof(InvestedUsd), "Invested capital must be greater than zero.");
}
