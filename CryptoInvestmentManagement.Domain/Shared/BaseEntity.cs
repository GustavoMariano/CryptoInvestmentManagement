namespace CryptoInvestmentManagement.Domain.Shared;

public abstract class BaseEntity
{
    public int Id { get; set; }
    public abstract string Validate();
}
