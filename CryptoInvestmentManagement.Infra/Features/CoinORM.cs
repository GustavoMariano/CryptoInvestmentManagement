using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra.Features;

public sealed class WalletRevisionMismatchException()
    : InvalidOperationException("The wallet changed after this portfolio assessment.");

public sealed class CoinORM(WalletDatabase wallet)
{
    public bool Insert(Coin position) => Insert(position, expected: null);

    public bool Insert(Coin position, WalletRevision? expected)
    {
        Validate(position);
        if (position.Id != 0)
            throw new ArgumentException("A new position must not specify its identifier.", nameof(position));

        using var access = wallet.AcquireAccess();
        RequireRevision(access, expected);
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

    internal (IReadOnlyList<Coin> Positions, WalletRevision Revision, IReadOnlyList<AssetQuoteSettings> Quotes) ReadPortfolioState()
    {
        using var access = wallet.AcquireAccess();
        return wallet.WithFeatures(write: false, (connection, transaction, layout) =>
        {
            var acquisition = layout.Version >= 8 ? WalletAcquisitionSchema.Read(connection, transaction) : [];
            var positions = WalletSchema.ReadPositions(connection, transaction, layout)
                .Select(row => new Coin(row.Id, row.Symbol, row.Quantity, row.AmountInvested, row.TargetProfitPrice)
                    { Acquisition = acquisition.GetValueOrDefault(row.Id) }).ToList();
            return ((IReadOnlyList<Coin>)positions.AsReadOnly(), wallet.ReadRevision(access),
                (IReadOnlyList<AssetQuoteSettings>)WalletImportSchema.ReadQuotes(connection, transaction));
        });
    }

    public bool IsCurrent(WalletRevision revision)
    {
        using var access = wallet.AcquireAccess();
        return wallet.Exists && wallet.ReadRevision(access) == revision;
    }

    public bool Update(int id, Coin position) => Update(id, position, expected: null);

    public bool Update(int id, Coin position, WalletRevision? expected)
    {
        Validate(position);
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        var existing = context.Coins.Find(id);
        if (existing is null)
            return false;
        RequireRevision(access, expected);

        existing.Symbol = position.Symbol;
        existing.Quantity = position.Quantity;
        existing.AmountInvested = position.AmountInvested;
        existing.TargetProfitPrice = position.TargetProfitPrice;
        if (context.ChangeTracker.HasChanges())
            WalletDatabase.AdvanceRevision(access);
        context.SaveChanges();
        return true;
    }

    public bool Delete(int id) => Delete(id, expected: null);

    public bool Delete(int id, WalletRevision? expected)
    {
        using var access = wallet.AcquireAccess();
        using var context = wallet.CreateContext();
        var existing = context.Coins.Find(id);
        if (existing is null)
            return false;
        RequireRevision(access, expected);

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

    private void RequireRevision(FileStream access, WalletRevision? expected)
    {
        if (expected is { } revision && wallet.ReadRevision(access) != revision)
            throw new WalletRevisionMismatchException();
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
