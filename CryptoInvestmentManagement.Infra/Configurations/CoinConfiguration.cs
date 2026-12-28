using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CryptoInvestmentManagement.Infra.Configurations;

public sealed class CoinConfiguration : IEntityTypeConfiguration<Coin>
{
    public void Configure(EntityTypeBuilder<Coin> builder)
    {
        builder.ToTable(WalletSchema.TableName);
        builder.HasKey(coin => coin.Id);
        builder.Property(coin => coin.Id).ValueGeneratedOnAdd();
        builder.Property(coin => coin.Symbol).HasColumnType("TEXT").IsRequired();

        builder.Property(coin => coin.Quantity).HasConversion<DecimalTextConverter>().HasColumnType("TEXT").IsRequired();
        builder.Property(coin => coin.AmountInvested).HasConversion<DecimalTextConverter>().HasColumnType("TEXT").IsRequired(false);
        builder.Property(coin => coin.TargetProfitPrice).HasConversion<DecimalTextConverter>().HasColumnType("TEXT").IsRequired();

        builder.Ignore(coin => coin.AveragePurchaseValue);
    }
}
