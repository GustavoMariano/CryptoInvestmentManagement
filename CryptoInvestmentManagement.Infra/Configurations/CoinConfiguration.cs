using CryptoInvestmentManagement.Domain.Coins;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CryptoInvestmentManagement.Infra.Configurations;

public class CoinConfiguration : IEntityTypeConfiguration<Coin>
{
    public void Configure(EntityTypeBuilder<Coin> builder)
    {
        builder.ToTable("TB_CRYPTO_COINS");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Symbol).HasColumnType("VARCHAR(50)").IsRequired(true);
        builder.Property(p => p.Quantity).HasColumnType("NUMERIC").IsRequired(true);
        builder.Property(p => p.AmountInvested).HasColumnType("REAL").IsRequired(true);
        builder.Property(p => p.TargetProfitPrice).HasColumnType("REAL").HasDefaultValue(0);

        builder.Ignore(p => p.PortfolioPercentage);
        builder.Ignore(p => p.AveragePurchaseValue);
        builder.Ignore(p => p.CurrentValueUsd);
        builder.Ignore(p => p.ProfitValue);
        builder.Ignore(p => p.ProfitPercentage);
        builder.Ignore(p => p.CurrentAmount);
    }
}