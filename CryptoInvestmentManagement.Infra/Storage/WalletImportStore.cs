using System.Collections.Immutable;
using CryptoInvestmentManagement.Domain.Finance;
using Microsoft.Data.Sqlite;
using static CryptoInvestmentManagement.Infra.Storage.WalletSchema;

namespace CryptoInvestmentManagement.Infra.Storage;

internal sealed record ImportGoalMove(Guid Goal, int PreviousPosition, int NewPosition);
internal sealed record WalletImportChange(string Symbol, CommittedImportAction Action, int? Survivor,
    ImmutableArray<int> Remove, decimal? Quantity, decimal? CapitalUsd, bool ManualOnly, ImmutableArray<ImportGoalMove> GoalMoves);
internal sealed record WalletImportWrite(CommittedImportBatch Batch, string? Backup, bool Replay);

internal sealed class WalletImportStore(WalletImportSnapshotReader reader)
{
    internal WalletImportWrite Apply(CommittedImportBatch batch, ImmutableArray<WalletImportChange> changes,
        Action<WalletImportSnapshot> validate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var wallet = reader.Database;
        if (!wallet.Exists)
            throw new FileNotFoundException("The wallet does not exist.");
        using var access = wallet.AcquireAccess();
        using var connection = WalletDatabase.Open(wallet.DatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction(deferred: false);
        var layout = CheckSchema(connection, transaction, legacy: false);
        var snapshot = reader.Read(connection, transaction, layout, token);
        foreach (var existing in snapshot.Batches)
        {
            if (existing.Id == batch.Id)
                return new WalletImportWrite(existing, null, Replay: true);
        }

        validate(snapshot);
        var prior = WalletImportSchema.ByAsset(snapshot.Batches);
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (WalletImportSchema.Conflict(prior[change.Symbol], batch.Digest, batch.Scope,
                batch.Start, batch.End, batch.CorrectsBatch) != ImportConflict.None)
                throw new InvalidOperationException("The import conflicts with an existing batch.");
        }

        var backup = wallet.BackupForMutation("pre-import", Read(connection, transaction));
        token.ThrowIfCancellationRequested();
        var settings = snapshot.QuoteSettings.ToDictionary(item => item.Symbol, StringComparer.Ordinal);
        var applied = ImmutableArray.CreateBuilder<CommittedImportAsset>(changes.Length);
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            int? survivor = change.Survivor;
            if (change.Action == CommittedImportAction.Add)
                survivor = Add(connection, transaction, change);
            else if (survivor is int target)
                Update(connection, transaction, change, target);

            foreach (var move in change.GoalMoves)
            {
                token.ThrowIfCancellationRequested();
                using var goal = Command(connection, transaction, """
                    UPDATE TB_FINANCIAL_GOALS SET PositionId = $new WHERE Id = $id AND PositionId = $old AND IsLegacy = 0
                    """);
                goal.Parameters.AddWithValue("$id", move.Goal.ToString("N"));
                goal.Parameters.AddWithValue("$old", move.PreviousPosition);
                goal.Parameters.AddWithValue("$new", move.NewPosition);
                RequireSingle(goal);
            }
            foreach (int id in change.Remove)
            {
                token.ThrowIfCancellationRequested();
                using var delete = Command(connection, transaction, "DELETE FROM TB_CRYPTO_COINS WHERE Id = $id");
                delete.Parameters.AddWithValue("$id", id);
                RequireSingle(delete);
            }
            if (survivor.HasValue && change.ManualOnly)
            {
                var saved = settings.GetValueOrDefault(change.Symbol);
                if (saved?.Mode != AssetQuoteMode.ManualOnly)
                    WalletImportSchema.WriteQuote(connection, transaction, new(change.Symbol, AssetQuoteMode.ManualOnly, saved?.ManualQuote));
            }

            var ids = survivor is int idSurviving ? change.Remove.Add(idSurviving) : change.Remove;
            applied.Add(new(change.Symbol, change.Action, survivor, ids.Sort()));
        }

        batch = batch with { Assets = applied.MoveToImmutable(), CommittedAt = DateTimeOffset.UtcNow };
        var sequence = WalletImportSchema.WriteBatch(connection, transaction, batch, token);
        var result = new WalletImportWrite(batch with { Sequence = sequence }, backup, Replay: false);
        validate(snapshot);
        token.ThrowIfCancellationRequested();
        WalletDatabase.AdvanceRevision(access);
        transaction.Commit();
        return result;
    }

    private static int Add(SqliteConnection connection, SqliteTransaction transaction, WalletImportChange change)
    {
        using var command = Command(connection, transaction, """
            INSERT INTO TB_CRYPTO_COINS (Symbol, Quantity, AmountInvested)
            VALUES ($symbol, $quantity, $capital) RETURNING Id
            """);
        command.Parameters.AddWithValue("$symbol", change.Symbol);
        AddDecimal(command, "$quantity", change.Quantity);
        AddDecimal(command, "$capital", change.CapitalUsd);
        return checked((int)(long)command.ExecuteScalar()!);
    }

    private static void Update(SqliteConnection connection, SqliteTransaction transaction, WalletImportChange change, int id)
    {
        using var command = Command(connection, transaction, """
            UPDATE TB_CRYPTO_COINS SET Quantity = $quantity, AmountInvested = $capital WHERE Id = $id
            """);
        command.Parameters.AddWithValue("$id", id);
        AddDecimal(command, "$quantity", change.Quantity);
        AddDecimal(command, "$capital", change.CapitalUsd);
        RequireSingle(command);
    }

    private static void RequireSingle(SqliteCommand command)
    {
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("The approved wallet record was not found.");
    }
}
