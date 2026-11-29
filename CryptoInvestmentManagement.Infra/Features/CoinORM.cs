using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra.Features;

public sealed class CoinORM(WalletDatabase wallet)
{
    public bool Insert(Coin position)
    {
        Validate(position);
        if (position.Id != 0)
            throw new ArgumentException("A new position must not specify its identifier.", nameof(position));

        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        context.Coins.Add(position);
        WalletDatabase.AdvanceRevision(access);
        context.SaveChanges();
        return true;
    }

    public List<Coin> GetAllCoins() => ReadPositions().Positions;

    public (List<Coin> Positions, WalletRevision Revision) ReadPositions()
    {
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        return (context.Coins.AsNoTracking().OrderBy(position => position.Id).ToList(), wallet.ReadRevision(access));
    }

    public bool IsCurrent(WalletRevision revision)
    {
        using var access = wallet.AcquireAccess();
        return wallet.Exists && wallet.ReadRevision(access) == revision;
    }

    public bool Update(int id, Coin position)
    {
        Validate(position);
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        var existing = context.Coins.Find(id);
        if (existing is null)
            return false;

        existing.Symbol = position.Symbol;
        existing.Quantity = position.Quantity;
        existing.AmountInvested = position.AmountInvested;
        existing.TargetProfitPrice = position.TargetProfitPrice;
        if (context.ChangeTracker.HasChanges())
            WalletDatabase.AdvanceRevision(access);
        context.SaveChanges();
        return true;
    }

    public bool Delete(int id)
    {
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        var existing = context.Coins.Find(id);
        if (existing is null)
            return false;

        context.Coins.Remove(existing);
        WalletDatabase.AdvanceRevision(access);
        context.SaveChanges();
        return true;
    }

    public Coin? GetById(int id)
    {
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        return context.Coins.AsNoTracking().SingleOrDefault(position => position.Id == id);
    }

    private static void Validate(Coin position)
    {
        ArgumentNullException.ThrowIfNull(position);
        var errors = position.Validate();
        if (errors.Length > 0)
            throw new ArgumentException(errors, nameof(position));
        if (position.Symbol?.Contains('\0') == true)
            throw new ArgumentException("The symbol must not contain a null character.", nameof(position));
    }
}
