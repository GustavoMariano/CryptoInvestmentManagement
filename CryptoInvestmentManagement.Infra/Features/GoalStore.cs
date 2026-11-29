using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Features;

public sealed class GoalStore(WalletDatabase wallet, TimeProvider? clock = null)
{
    private const string Columns = "Id, Type, Desired, AssetSymbol, PositionId, Name, CreatedUtcTicks, IsLegacy";

    public IReadOnlyList<FinancialGoal> GetAll() => wallet.WithFeatures(write: false, (connection, transaction) =>
        Read(connection, transaction));

    public FinancialGoal? Get(Guid id) => wallet.WithFeatures(write: false, (connection, transaction) =>
        Find(connection, transaction, id));

    public FinancialGoal Create(GoalDraft draft)
    {
        var definition = draft.Validate();
        var goal = new FinancialGoal(Guid.NewGuid(), definition, (clock ?? TimeProvider.System).GetUtcNow(), false);
        return wallet.WithFeatures(write: true, (connection, transaction) =>
        {
            if (definition.PositionId is int positionId)
                RequirePosition(connection, transaction, positionId);
            Insert(connection, transaction, goal);
            return goal;
        });
    }

    public FinancialGoal? Update(Guid id, GoalDraft draft)
    {
        var definition = draft.Validate();
        using var access = wallet.AcquireAccess();
        return wallet.WithFeatures(write: true, (connection, transaction) =>
        {
            var existing = Find(connection, transaction, id);
            if (existing is null)
                return null;
            if (definition.PositionId is int positionId && positionId != existing.Definition.PositionId)
                RequirePosition(connection, transaction, positionId);

            var staysLinked = existing.IsLegacy && definition.Type == GoalType.PositionValue &&
                definition.PositionId == existing.Definition.PositionId;
            var updated = existing with { Definition = definition, IsLegacy = staysLinked };
            using var command = WalletSchema.Command(connection, transaction, """
                UPDATE TB_FINANCIAL_GOALS SET Type = $type, Desired = $desired, AssetSymbol = $asset,
                    PositionId = $position, Name = $name, IsLegacy = $legacy WHERE Id = $id
                """);
            Bind(command, updated);
            command.ExecuteNonQuery();
            if (existing.IsLegacy &&
                SetLegacyTarget(connection, transaction, existing.Definition.PositionId!.Value, staysLinked ? definition.Desired : 0m))
                WalletDatabase.AdvanceRevision(access);
            return updated;
        });
    }

    public bool Delete(Guid id)
    {
        using var access = wallet.AcquireAccess();
        return wallet.WithFeatures(write: true, (connection, transaction) =>
        {
            var existing = Find(connection, transaction, id);
            if (existing is null)
                return false;

            using var command = WalletSchema.Command(connection, transaction, "DELETE FROM TB_FINANCIAL_GOALS WHERE Id = $id");
            command.Parameters.AddWithValue("$id", id.ToString("N"));
            command.ExecuteNonQuery();
            if (existing.IsLegacy && SetLegacyTarget(connection, transaction, existing.Definition.PositionId!.Value, 0m))
                WalletDatabase.AdvanceRevision(access);
            return true;
        });
    }

    internal static IReadOnlyList<FinancialGoal> Read(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = WalletSchema.Command(connection, transaction, $"SELECT {Columns} FROM TB_FINANCIAL_GOALS ORDER BY CreatedUtcTicks, Id");
        using var reader = command.ExecuteReader();
        var goals = new List<FinancialGoal>();
        while (reader.Read())
            goals.Add(ReadGoal(reader));
        return goals.AsReadOnly();
    }

    internal static void Insert(SqliteConnection connection, SqliteTransaction transaction, FinancialGoal goal)
    {
        using var command = WalletSchema.Command(connection, transaction, $"""
            INSERT INTO TB_FINANCIAL_GOALS ({Columns})
            VALUES ($id, $type, $desired, $asset, $position, $name, $created, $legacy)
            """);
        Bind(command, goal);
        command.Parameters.AddWithValue("$created", goal.CreatedAtUtc.UtcTicks);
        command.ExecuteNonQuery();
    }

    private static FinancialGoal? Find(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        using var command = WalletSchema.Command(connection, transaction, $"SELECT {Columns} FROM TB_FINANCIAL_GOALS WHERE Id = $id");
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadGoal(reader) : null;
    }

    private static FinancialGoal ReadGoal(SqliteDataReader reader)
    {
        var draft = new GoalDraft((GoalType)reader.GetInt32(1), DecimalTextConverter.ReadCanonical(reader.GetString(2)),
            WalletSchema.Text(reader, 3), reader.IsDBNull(4) ? null : reader.GetInt32(4), WalletSchema.Text(reader, 5));
        try
        {
            if (draft.Validate() != draft)
                throw new InvalidDataException("The wallet contains a noncanonical goal.");
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("The wallet contains an invalid goal.", error);
        }
        return new FinancialGoal(Guid.ParseExact(reader.GetString(0), "N"), draft,
            new DateTimeOffset(reader.GetInt64(6), TimeSpan.Zero), reader.GetBoolean(7));
    }

    private static void Bind(SqliteCommand command, FinancialGoal goal)
    {
        var draft = goal.Definition;
        command.Parameters.AddWithValue("$id", goal.Id.ToString("N"));
        command.Parameters.AddWithValue("$type", (int)draft.Type);
        WalletSchema.AddDecimal(command, "$desired", draft.Desired);
        command.Parameters.AddWithValue("$asset", (object?)draft.AssetSymbol ?? DBNull.Value);
        command.Parameters.AddWithValue("$position", (object?)draft.PositionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$name", (object?)draft.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("$legacy", goal.IsLegacy);
    }

    private static bool SetLegacyTarget(SqliteConnection connection, SqliteTransaction transaction, int id, decimal target)
    {
        using var command = WalletSchema.Command(connection, transaction,
            "UPDATE TB_CRYPTO_COINS SET TargetProfitPrice = $target WHERE Id = $position AND TargetProfitPrice <> $target");
        WalletSchema.AddDecimal(command, "$target", target);
        command.Parameters.AddWithValue("$position", id);
        return command.ExecuteNonQuery() != 0;
    }

    private static void RequirePosition(SqliteConnection connection, SqliteTransaction transaction, int id)
    {
        using var command = WalletSchema.Command(connection, transaction, "SELECT 1 FROM TB_CRYPTO_COINS WHERE Id = $position");
        command.Parameters.AddWithValue("$position", id);
        if (command.ExecuteScalar() is null)
            throw new KeyNotFoundException("The associated position does not exist.");
    }
}
