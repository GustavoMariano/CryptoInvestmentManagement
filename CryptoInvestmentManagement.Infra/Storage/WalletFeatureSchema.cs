using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Storage;

internal static class WalletFeatureSchema
{
    private const string PositiveLegacy = "NEW.TargetProfitPrice <> '0' AND NEW.TargetProfitPrice NOT GLOB '-*'";
    private const string LegacyFields = "Id, Type, Desired, PositionId, CreatedUtcTicks, IsLegacy";
    private const string CreatedNow = "unixepoch('now') * 10000000 + 621355968000000000";
    private static readonly string InsertLegacy = $"""
        INSERT INTO TB_FINANCIAL_GOALS ({LegacyFields})
        SELECT lower(hex(randomblob(16))), 7, NEW.TargetProfitPrice, NEW.Id, {CreatedNow}, 1
        """;

    internal static readonly SchemaObject[] Objects =
    [
        new("TB_FINANCIAL_GOALS", "table", $"""
            CREATE TABLE TB_FINANCIAL_GOALS (
                Id TEXT NOT NULL PRIMARY KEY CHECK (length(Id) = 32 AND Id NOT GLOB '*[^0-9a-f]*'),
                Type INTEGER NOT NULL CHECK (Type BETWEEN 1 AND 9),
                Desired TEXT NOT NULL CHECK ({WalletSchema.DecimalCheck("Desired", signed: true)}
                    AND Desired NOT GLOB '-*' AND (Desired <> '0' OR Type IN (2, 3, 8, 9))),
                AssetSymbol TEXT,
                PositionId INTEGER CHECK (PositionId BETWEEN 1 AND 2147483647),
                Name TEXT,
                CreatedUtcTicks INTEGER NOT NULL CHECK (CreatedUtcTicks BETWEEN 0 AND 3155378975999999999),
                IsLegacy INTEGER NOT NULL CHECK (IsLegacy IN (0, 1) AND (IsLegacy = 0 OR Type = 7)),
                CHECK ((Type BETWEEN 1 AND 3 AND AssetSymbol IS NULL AND PositionId IS NULL)
                    OR (Type BETWEEN 4 AND 6 AND AssetSymbol IS NOT NULL AND length(AssetSymbol) BETWEEN 1 AND 128 AND PositionId IS NULL)
                    OR (Type BETWEEN 7 AND 9 AND AssetSymbol IS NULL AND PositionId IS NOT NULL))
            ) STRICT
            """),
        new("IX_FINANCIAL_GOALS_LegacyPosition", "index", """
            CREATE UNIQUE INDEX IX_FINANCIAL_GOALS_LegacyPosition ON TB_FINANCIAL_GOALS (PositionId) WHERE IsLegacy = 1
            """),
        new("TR_CRYPTO_COINS_InsertLegacyGoal", "trigger", $"""
            CREATE TRIGGER TR_CRYPTO_COINS_InsertLegacyGoal AFTER INSERT ON TB_CRYPTO_COINS
            WHEN {PositiveLegacy}
            BEGIN
                {InsertLegacy};
            END
            """),
        new("TR_CRYPTO_COINS_UpdateLegacyGoal", "trigger", $"""
            CREATE TRIGGER TR_CRYPTO_COINS_UpdateLegacyGoal AFTER UPDATE OF TargetProfitPrice ON TB_CRYPTO_COINS
            WHEN NEW.TargetProfitPrice <> OLD.TargetProfitPrice
            BEGIN
                UPDATE TB_FINANCIAL_GOALS SET Desired = NEW.TargetProfitPrice
                WHERE PositionId = NEW.Id AND IsLegacy = 1 AND {PositiveLegacy};
                {InsertLegacy}
                WHERE {PositiveLegacy} AND NOT EXISTS (
                    SELECT 1 FROM TB_FINANCIAL_GOALS WHERE PositionId = NEW.Id AND IsLegacy = 1
                );
                DELETE FROM TB_FINANCIAL_GOALS WHERE PositionId = NEW.Id AND IsLegacy = 1 AND NOT ({PositiveLegacy});
            END
            """),
        new("TB_PORTFOLIO_HISTORY", "table", $"""
            CREATE TABLE TB_PORTFOLIO_HISTORY (
                ReferenceDate TEXT NOT NULL PRIMARY KEY CHECK (date(ReferenceDate, '+0 days') IS ReferenceDate),
                EvaluatedUtcTicks INTEGER NOT NULL CHECK (EvaluatedUtcTicks BETWEEN 0 AND 3155378975999999999),
                StartOrder INTEGER NOT NULL CHECK (StartOrder >= 0),
                LocalOffsetMinutes INTEGER NOT NULL CHECK (LocalOffsetMinutes BETWEEN -840 AND 840),
                Invested TEXT CHECK ({WalletSchema.DecimalCheck("Invested", signed: true)}),
                Value TEXT CHECK ({WalletSchema.DecimalCheck("Value", signed: true)}),
                Profit TEXT CHECK ({WalletSchema.DecimalCheck("Profit", signed: true)}),
                ReturnPercentage TEXT CHECK ({WalletSchema.DecimalCheck("ReturnPercentage", signed: true)}),
                ValuedSubtotal TEXT CHECK ({WalletSchema.DecimalCheck("ValuedSubtotal", signed: true)}),
                PositionCount INTEGER NOT NULL CHECK (PositionCount BETWEEN 0 AND 2147483647),
                ValuedCount INTEGER NOT NULL CHECK (ValuedCount BETWEEN 0 AND PositionCount),
                Coverage INTEGER NOT NULL CHECK (Coverage BETWEEN 0 AND 4),
                Stale INTEGER NOT NULL CHECK (Stale IN (0, 1))
            ) STRICT
            """),
        new("TB_PORTFOLIO_HISTORY_POSITIONS", "table", $"""
            CREATE TABLE TB_PORTFOLIO_HISTORY_POSITIONS (
                ReferenceDate TEXT NOT NULL REFERENCES TB_PORTFOLIO_HISTORY (ReferenceDate) ON DELETE CASCADE,
                PositionId INTEGER NOT NULL CHECK (PositionId BETWEEN 1 AND 2147483647),
                Symbol TEXT NOT NULL CHECK (length(Symbol) > 0),
                MarketPair TEXT,
                Quantity TEXT NOT NULL CHECK ({WalletSchema.DecimalCheck("Quantity")}),
                Invested TEXT NOT NULL CHECK ({WalletSchema.DecimalCheck("Invested")}),
                AveragePrice TEXT CHECK ({WalletSchema.DecimalCheck("AveragePrice")}),
                Quote TEXT CHECK ({WalletSchema.DecimalCheck("Quote")}),
                Value TEXT CHECK ({WalletSchema.DecimalCheck("Value", signed: true)}),
                Profit TEXT CHECK ({WalletSchema.DecimalCheck("Profit", signed: true)}),
                ReturnPercentage TEXT CHECK ({WalletSchema.DecimalCheck("ReturnPercentage", signed: true)}),
                QuoteState INTEGER NOT NULL CHECK (QuoteState BETWEEN 0 AND 4),
                QuoteUtcTicks INTEGER CHECK (QuoteUtcTicks BETWEEN 0 AND 3155378975999999999),
                AmbiguousAsset INTEGER NOT NULL CHECK (AmbiguousAsset IN (0, 1)),
                CHECK ((Quote IS NULL AND QuoteUtcTicks IS NULL AND MarketPair IS NULL AND QuoteState IN (0, 4))
                    OR (Quote IS NOT NULL AND QuoteUtcTicks IS NOT NULL AND MarketPair IS NOT NULL AND QuoteState IN (1, 2, 3))),
                PRIMARY KEY (ReferenceDate, PositionId)
            ) STRICT
            """)
    ];

    internal static string SqlForVersion(SchemaObject schema, int version) => version >= 6 && schema.Name == "TB_PORTFOLIO_HISTORY_POSITIONS"
        ? schema.Sql.Replace("Invested TEXT NOT NULL", "Invested TEXT", StringComparison.Ordinal) : schema.Sql;

    internal static void Create(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var schema in Objects)
        {
            using var command = WalletSchema.Command(connection, transaction, SqlForVersion(schema, WalletSchema.CurrentVersion));
            command.ExecuteNonQuery();
        }
    }

    internal static void SeedLegacyGoals(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = WalletSchema.Command(connection, transaction, $"""
            INSERT INTO TB_FINANCIAL_GOALS ({LegacyFields})
            SELECT lower(hex(randomblob(16))), 7, TargetProfitPrice, Id, {CreatedNow}, 1
            FROM TB_CRYPTO_COINS WHERE TargetProfitPrice <> '0' AND TargetProfitPrice NOT GLOB '-*'
            """);
        command.ExecuteNonQuery();
    }

    internal static WalletExtras Read(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<StoredPosition> positions)
    {
        var goals = GoalStore.Read(connection, transaction);
        var linked = goals.Where(goal => goal.IsLegacy).ToDictionary(goal => goal.Definition.PositionId!.Value);
        foreach (var position in positions)
        {
            var hasGoal = linked.TryGetValue(position.Id, out var goal);
            if ((position.TargetProfitPrice > 0m) != hasGoal || (hasGoal && goal!.Definition.Desired != position.TargetProfitPrice))
                throw new InvalidDataException("A position target does not match its legacy goal.");
        }
        using var check = WalletSchema.Command(connection, transaction, "PRAGMA foreign_key_check");
        using var reader = check.ExecuteReader();
        if (reader.Read())
            throw new InvalidDataException("The wallet contains disconnected history details.");
        reader.Close();

        return new WalletExtras(goals, HistoryStore.Read(connection, transaction));
    }

    internal static void Clear(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = WalletSchema.Command(connection, transaction, """
            DELETE FROM TB_FINANCIAL_GOALS;
            DELETE FROM TB_PORTFOLIO_HISTORY_POSITIONS;
            DELETE FROM TB_PORTFOLIO_HISTORY;
            """);
        command.ExecuteNonQuery();
    }

    internal static void Restore(SqliteConnection connection, SqliteTransaction transaction, WalletExtras extras)
    {
        Clear(connection, transaction);
        foreach (var goal in extras.Goals)
            GoalStore.Insert(connection, transaction, goal);
        foreach (var history in extras.History)
            HistoryStore.Write(connection, transaction, history);
    }

    internal sealed record SchemaObject(string Name, string Type, string Sql);
}

internal sealed record WalletExtras(IReadOnlyList<FinancialGoal> Goals, IReadOnlyList<StoredHistory> History);
