using CryptoInvestmentManagement.Domain.Coins;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra;

public class CryptoInvestmentManagementDBContext : DbContext
{
    public DbSet<Coin> Coins { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        SQLitePCL.Batteries.Init();
        var connectionString = $"Data Source={AppDomain.CurrentDomain.BaseDirectory}..\\..\\..\\..\\CryptoInvestmentManagement.Infra\\Db\\CIM.db;";

        optionsBuilder
            .UseSqlite(connectionString);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CryptoInvestmentManagementDBContext).Assembly);
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            var properties = entity.GetProperties().Where(p => p.ClrType == typeof(decimal));

            foreach (var property in properties)
                if (string.IsNullOrEmpty(property.GetColumnType()) && !property.GetMaxLength().HasValue)
                    property.SetColumnType("decimal(18,2)");
        }
    }
}
