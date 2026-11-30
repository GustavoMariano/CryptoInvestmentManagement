using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Configurations;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra;

public sealed class CryptoInvestmentManagementDBContext(
    DbContextOptions<CryptoInvestmentManagementDBContext> options) : DbContext(options)
{
    public DbSet<Coin> Coins => Set<Coin>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfiguration(new CoinConfiguration());
}
