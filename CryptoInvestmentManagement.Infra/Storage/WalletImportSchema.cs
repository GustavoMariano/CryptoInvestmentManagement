using System.Collections.Immutable;
using CryptoInvestmentManagement.Domain.Finance;
using Microsoft.Data.Sqlite;
using static CryptoInvestmentManagement.Infra.Storage.WalletSchema;

namespace CryptoInvestmentManagement.Infra.Storage;

internal static class WalletImportSchema
{
    internal static readonly WalletFeatureSchema.SchemaObject[] Objects =
    [
        new("TB_ASSET_QUOTE_SETTINGS", "table", $"""
            CREATE TABLE TB_ASSET_QUOTE_SETTINGS (
                Symbol TEXT NOT NULL PRIMARY KEY CHECK(length(Symbol) BETWEEN 1 AND 128),
                Mode INTEGER NOT NULL CHECK(Mode IN (0, 1)),
                PriceUsd TEXT CHECK({DecimalCheck("PriceUsd")}),
                QuotedUtcTicks INTEGER CHECK(QuotedUtcTicks BETWEEN 1 AND 3155378975999999999),
                Source TEXT CHECK(length(Source) BETWEEN 1 AND 512),
                CHECK((PriceUsd IS NULL AND QuotedUtcTicks IS NULL AND Source IS NULL)
                    OR (PriceUsd IS NOT NULL AND QuotedUtcTicks IS NOT NULL AND Source IS NOT NULL))
            ) STRICT
            """),
        new("TB_HISTORY_MANUAL_QUOTES", "table", """
            CREATE TABLE TB_HISTORY_MANUAL_QUOTES (
                ReferenceDate TEXT NOT NULL,
                PositionId INTEGER NOT NULL,
                Source TEXT NOT NULL CHECK(length(Source) BETWEEN 1 AND 512),
                PRIMARY KEY(ReferenceDate, PositionId),
                FOREIGN KEY(ReferenceDate, PositionId)
                    REFERENCES TB_PORTFOLIO_HISTORY_POSITIONS(ReferenceDate, PositionId) ON DELETE CASCADE
            ) STRICT
            """)
    ];

    internal static readonly WalletFeatureSchema.SchemaObject[] LegacyObjects =
    [
        new("TB_IMPORT_BATCHES", "table", """
            CREATE TABLE TB_IMPORT_BATCHES (
                Sequence INTEGER PRIMARY KEY CHECK(Sequence > 0),
                Id TEXT NOT NULL UNIQUE CHECK(length(Id) = 32 AND Id NOT GLOB '*[^0-9a-f]*'),
                Digest TEXT NOT NULL CHECK(length(Digest) = 64 AND Digest NOT GLOB '*[^0-9A-F]*'),
                Scope TEXT NOT NULL CHECK(Scope = 'Spot'),
                StartUtcTicks INTEGER NOT NULL CHECK(StartUtcTicks BETWEEN 0 AND 3155378975999999999),
                EndUtcTicks INTEGER NOT NULL CHECK(EndUtcTicks BETWEEN StartUtcTicks AND 3155378975999999999),
                RulesVersion INTEGER NOT NULL CHECK(RulesVersion > 0),
                CommittedUtcTicks INTEGER NOT NULL CHECK(CommittedUtcTicks BETWEEN 1 AND 3155378975999999999),
                CorrectsBatch TEXT REFERENCES TB_IMPORT_BATCHES(Id),
                CHECK(CorrectsBatch IS NULL OR CorrectsBatch <> Id)
            ) STRICT
            """),
        new("TB_IMPORT_ACTIONS", "table", """
            CREATE TABLE TB_IMPORT_ACTIONS (
                BatchId TEXT NOT NULL REFERENCES TB_IMPORT_BATCHES(Id),
                Symbol TEXT NOT NULL CHECK(length(Symbol) BETWEEN 1 AND 128),
                Action INTEGER NOT NULL CHECK(Action BETWEEN 1 AND 4),
                SurvivingId INTEGER CHECK(SurvivingId BETWEEN 1 AND 2147483647),
                CHECK((Action = 4) = (SurvivingId IS NULL)),
                PRIMARY KEY(BatchId, Symbol)
            ) STRICT
            """),
        new("IX_IMPORT_ACTIONS_Symbol", "index",
            "CREATE INDEX IX_IMPORT_ACTIONS_Symbol ON TB_IMPORT_ACTIONS (Symbol, BatchId)"),
        new("TB_IMPORT_POSITION_IDS", "table", """
            CREATE TABLE TB_IMPORT_POSITION_IDS (
                BatchId TEXT NOT NULL,
                Symbol TEXT NOT NULL,
                PositionId INTEGER NOT NULL CHECK(PositionId BETWEEN 1 AND 2147483647),
                PRIMARY KEY(BatchId, Symbol, PositionId),
                FOREIGN KEY(BatchId, Symbol) REFERENCES TB_IMPORT_ACTIONS(BatchId, Symbol)
            ) STRICT
            """)
    ];

    internal static void Create(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var item in Objects)
        {
            using var command = Command(connection, transaction, item.Sql);
            command.ExecuteNonQuery();
        }
    }

    internal static ImmutableArray<AssetQuoteSettings> ReadQuotes(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction,
            "SELECT Symbol, Mode, PriceUsd, QuotedUtcTicks, Source FROM TB_ASSET_QUOTE_SETTINGS ORDER BY Symbol");
        using var reader = command.ExecuteReader();
        var rows = ImmutableArray.CreateBuilder<AssetQuoteSettings>();
        while (reader.Read())
        {
            string symbol = reader.GetString(0);
            if (MarketPrice.NormalizeSymbol(symbol) != symbol)
                throw new InvalidDataException("Noncanonical quote settings symbol.");
            ManualUsdQuote? quote = Decimal(reader, 2) is decimal price
                ? new ManualUsdQuote(price, new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), reader.GetString(4)) : null;
            if (quote?.Validate() != quote)
                throw new InvalidDataException("Noncanonical manual quote.");
            rows.Add(new(symbol, (AssetQuoteMode)reader.GetInt32(1), quote));
        }
        return rows.ToImmutable();
    }

    internal static void WriteQuote(SqliteConnection connection, SqliteTransaction transaction, AssetQuoteSettings settings)
    {
        using var command = Command(connection, transaction, """
            INSERT INTO TB_ASSET_QUOTE_SETTINGS (Symbol, Mode, PriceUsd, QuotedUtcTicks, Source)
            VALUES ($symbol, $mode, $price, $at, $source)
            ON CONFLICT(Symbol) DO UPDATE SET Mode=excluded.Mode, PriceUsd=excluded.PriceUsd,
                QuotedUtcTicks=excluded.QuotedUtcTicks, Source=excluded.Source
            """);
        command.Parameters.AddWithValue("$symbol", settings.Symbol);
        command.Parameters.AddWithValue("$mode", (int)settings.Mode);
        AddDecimal(command, "$price", settings.ManualQuote?.PriceUsd);
        command.Parameters.AddWithValue("$at", (object?)settings.ManualQuote?.QuotedAtUtc.UtcTicks ?? DBNull.Value);
        command.Parameters.AddWithValue("$source", (object?)settings.ManualQuote?.Source ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    internal static void Restore(SqliteConnection connection, SqliteTransaction transaction, ImmutableArray<AssetQuoteSettings> quotes)
    {
        using var clear = Command(connection, transaction, "DELETE FROM TB_ASSET_QUOTE_SETTINGS");
        clear.ExecuteNonQuery();
        foreach (var quote in quotes)
            WriteQuote(connection, transaction, quote);
    }

    internal static void DropLegacyTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = Command(connection, transaction, """
            DROP TABLE TB_IMPORT_POSITION_IDS;
            DROP TABLE TB_IMPORT_ACTIONS;
            DROP TABLE TB_IMPORT_BATCHES;
            """);
        command.ExecuteNonQuery();
    }
}
