using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Storage;

public sealed record ImportWalletPosition(int Id, string Symbol, decimal Quantity, decimal? CapitalUsd,
    decimal TargetProfitPrice, string? HistoricalMarketAssetId, long HistoricalEntries)
{
    public PositionAcquisition? Acquisition { get; init; }
}

public readonly record struct ImportWalletRevision(string Digest);

public sealed record WalletImportSnapshot(ImmutableArray<ImportWalletPosition> Positions,
    ImmutableArray<FinancialGoal> Goals, ImportWalletRevision Revision, ImmutableArray<AssetQuoteSettings> QuoteSettings);

public sealed class WalletImportSnapshotReader(WalletDatabase wallet)
{
    internal WalletDatabase Database => wallet;

    public WalletImportSnapshot Read(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return wallet.WithFeatures(write: false, (connection, transaction, layout) =>
            Read(connection, transaction, layout, cancellationToken), allowPrevious: true);
    }

    internal WalletImportSnapshot Read(SqliteConnection connection, SqliteTransaction transaction,
        WalletLayout layout, CancellationToken cancellationToken)
    {
        if (layout.Version < 4)
            throw new InvalidDataException("The import preview requires wallet schema v4 or later.");
        var stored = WalletSchema.ReadPositions(connection, transaction, layout);
        var sequence = WalletSchema.ReadPositionSequence(connection, transaction, stored);
        var goals = GoalStore.Read(connection, transaction).ToImmutableArray();
        var history = new Dictionary<int, long>();
        using (var command = WalletSchema.Command(connection, transaction, """
            SELECT PositionId, COUNT(*) FROM TB_PORTFOLIO_HISTORY_POSITIONS GROUP BY PositionId
            """))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                history.Add(reader.GetInt32(0), reader.GetInt64(1));
            }
        }

        var positions = ImmutableArray.CreateBuilder<ImportWalletPosition>(stored.Count);
        var acquisition = layout.Version >= 8 ? WalletAcquisitionSchema.Read(connection, transaction) : [];
        foreach (var position in stored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            positions.Add(new(position.Id, position.Symbol, position.Quantity, position.AmountInvested,
                position.TargetProfitPrice, position.HistoricalAssetId, history.GetValueOrDefault(position.Id))
                { Acquisition = acquisition.GetValueOrDefault(position.Id) });
        }
        var frozen = positions.MoveToImmutable();
        var quotes = layout.Version >= 5 ? WalletImportSchema.ReadQuotes(connection, transaction) : [];
        var digest = Digest(layout.Version, sequence, frozen, goals, quotes, cancellationToken);
        return new WalletImportSnapshot(frozen, goals, new ImportWalletRevision(digest), quotes);
    }

    private string Digest(int schema, int sequence, ImmutableArray<ImportWalletPosition> positions,
        ImmutableArray<FinancialGoal> goals, ImmutableArray<AssetQuoteSettings> quotes, CancellationToken token)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(OperatingSystem.IsWindows() ? wallet.DatabasePath.ToUpperInvariant() : wallet.DatabasePath);
        writer.Write(schema);
        writer.Write(sequence);
        writer.Write(positions.Length);
        foreach (var position in positions)
        {
            token.ThrowIfCancellationRequested();
            writer.Write(position.Id);
            writer.Write(position.Symbol);
            writer.Write(position.Quantity);
            writer.Write(position.CapitalUsd.HasValue);
            if (position.CapitalUsd is decimal capital)
                writer.Write(capital);
            writer.Write(position.TargetProfitPrice);
            writer.Write(position.HistoricalMarketAssetId is not null);
            if (position.HistoricalMarketAssetId is { } identity)
                writer.Write(identity);
            writer.Write(position.HistoricalEntries);
            writer.Write(position.Acquisition is not null);
            if (position.Acquisition is { } acquisition)
            {
                foreach (var amount in new[] { acquisition.AcquiredQuantity, acquisition.SoldQuantity, acquisition.OutlayUsd,
                    acquisition.KnownRemainingUsd, acquisition.UnpricedQuantity })
                {
                    writer.Write(amount.HasValue);
                    if (amount.HasValue)
                        writer.Write(amount.Value);
                }
                writer.Write(acquisition.Estimated);
                writer.Write(acquisition.Source);
            }
        }
        writer.Write(goals.Length);
        foreach (var goal in goals)
        {
            token.ThrowIfCancellationRequested();
            writer.Write(goal.Id.ToByteArray());
            writer.Write((int)goal.Definition.Type);
            writer.Write(goal.Definition.Desired);
            writer.Write(goal.Definition.AssetSymbol is not null);
            if (goal.Definition.AssetSymbol is { } asset)
                writer.Write(asset);
            writer.Write(goal.Definition.PositionId ?? 0);
            writer.Write(goal.Definition.Name is not null);
            if (goal.Definition.Name is { } name)
                writer.Write(name);
            writer.Write(goal.CreatedAtUtc.UtcTicks);
            writer.Write(goal.IsLegacy);
        }
        writer.Write(quotes.Length);
        foreach (var quote in quotes)
        {
            token.ThrowIfCancellationRequested();
            writer.Write(quote.Symbol);
            writer.Write((int)quote.Mode);
            writer.Write(quote.ManualQuote is not null);
            if (quote.ManualQuote is { } manual)
            {
                writer.Write(manual.PriceUsd);
                writer.Write(manual.QuotedAtUtc.UtcTicks);
                writer.Write(manual.Source);
            }
        }
        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }
}
