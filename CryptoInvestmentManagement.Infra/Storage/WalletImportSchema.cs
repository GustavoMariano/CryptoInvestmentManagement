using System.Collections.Immutable;
using CryptoInvestmentManagement.Domain.Finance;
using Microsoft.Data.Sqlite;
using static CryptoInvestmentManagement.Infra.Storage.WalletSchema;

namespace CryptoInvestmentManagement.Infra.Storage;

public enum CommittedImportAction { Add = 1, Replace, Consolidate, Remove }

public sealed record CommittedImportAsset(string Symbol, CommittedImportAction Action, int? SurvivingId,
    ImmutableArray<int> AffectedIds);

public sealed record CommittedImportBatch(long Sequence, Guid Id, string Digest, string Scope,
    DateTimeOffset Start, DateTimeOffset End, int RulesVersion, DateTimeOffset CommittedAt,
    Guid? CorrectsBatch, ImmutableArray<CommittedImportAsset> Assets);

internal enum ImportConflict { None, SameFile, Overlap, InvalidCorrection }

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
                ? new ManualUsdQuote(price, Utc(reader.GetInt64(3)), reader.GetString(4)) : null;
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

    internal static ImmutableArray<CommittedImportBatch> ReadBatches(SqliteConnection connection, SqliteTransaction transaction,
        CancellationToken token = default)
    {
        var assets = new Dictionary<Guid, List<CommittedImportAsset>>();
        var ids = new Dictionary<(Guid Batch, string Asset), List<int>>();
        using (var command = Command(connection, transaction,
            "SELECT BatchId, Symbol, PositionId FROM TB_IMPORT_POSITION_IDS ORDER BY BatchId, Symbol, PositionId"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var key = (Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1));
                if (!ids.TryGetValue(key, out var positions))
                    ids.Add(key, positions = []);
                positions.Add(reader.GetInt32(2));
            }
        }
        using (var command = Command(connection, transaction,
            "SELECT BatchId, Symbol, Action, SurvivingId FROM TB_IMPORT_ACTIONS ORDER BY BatchId, Symbol"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var batch = Guid.ParseExact(reader.GetString(0), "N");
                string asset = reader.GetString(1);
                var action = (CommittedImportAction)reader.GetInt32(2);
                int? survivor = reader.IsDBNull(3) ? null : reader.GetInt32(3);
                if (!ids.Remove((batch, asset), out var positions) || MarketPrice.NormalizeSymbol(asset) != asset ||
                    survivor is int position && !positions.Contains(position) ||
                    (action == CommittedImportAction.Consolidate ? positions.Count < 2 : positions.Count != 1))
                    throw new InvalidDataException("Invalid committed import action.");
                if (!assets.TryGetValue(batch, out var list))
                    assets.Add(batch, list = []);
                list.Add(new(asset, action, survivor, positions.ToImmutableArray()));
            }
        }
        var result = ImmutableArray.CreateBuilder<CommittedImportBatch>();
        var prior = new HashSet<Guid>();
        using (var command = Command(connection, transaction, """
            SELECT Sequence, Id, Digest, Scope, StartUtcTicks, EndUtcTicks, RulesVersion, CommittedUtcTicks, CorrectsBatch
            FROM TB_IMPORT_BATCHES ORDER BY Sequence
            """))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = Guid.ParseExact(reader.GetString(1), "N");
                Guid? parent = reader.IsDBNull(8) ? null : Guid.ParseExact(reader.GetString(8), "N");
                if (!assets.Remove(id, out var rows) || parent is Guid previous && !prior.Contains(previous))
                    throw new InvalidDataException("Invalid committed import batch.");
                prior.Add(id);
                result.Add(new(reader.GetInt64(0), id, reader.GetString(2), reader.GetString(3), Utc(reader.GetInt64(4)),
                    Utc(reader.GetInt64(5)), reader.GetInt32(6), Utc(reader.GetInt64(7)), parent, rows.ToImmutableArray()));
            }
        }
        if (assets.Count != 0 || ids.Count != 0)
            throw new InvalidDataException("Disconnected committed import actions.");
        return result.ToImmutable();
    }

    internal static long WriteBatch(SqliteConnection connection, SqliteTransaction transaction, CommittedImportBatch batch,
        CancellationToken token = default)
    {
        long sequence;
        using (var command = Command(connection, transaction, """
            INSERT INTO TB_IMPORT_BATCHES VALUES ($sequence, $id, $digest, $scope, $start, $end, $rules, $date, $parent)
            RETURNING Sequence
            """))
        {
            command.Parameters.AddWithValue("$sequence", batch.Sequence > 0 ? batch.Sequence : DBNull.Value);
            command.Parameters.AddWithValue("$id", batch.Id.ToString("N"));
            command.Parameters.AddWithValue("$digest", batch.Digest);
            command.Parameters.AddWithValue("$scope", batch.Scope);
            command.Parameters.AddWithValue("$start", batch.Start.UtcTicks);
            command.Parameters.AddWithValue("$end", batch.End.UtcTicks);
            command.Parameters.AddWithValue("$rules", batch.RulesVersion);
            command.Parameters.AddWithValue("$date", batch.CommittedAt.UtcTicks);
            command.Parameters.AddWithValue("$parent", (object?)batch.CorrectsBatch?.ToString("N") ?? DBNull.Value);
            sequence = (long)command.ExecuteScalar()!;
        }
        using var action = Command(connection, transaction, "INSERT INTO TB_IMPORT_ACTIONS VALUES ($batch, $symbol, $kind, $survivor)");
        using var detail = Command(connection, transaction, "INSERT INTO TB_IMPORT_POSITION_IDS VALUES ($batch, $symbol, $position)");
        action.Parameters.AddWithValue("$batch", batch.Id.ToString("N"));
        detail.Parameters.AddWithValue("$batch", batch.Id.ToString("N"));
        var asset = action.Parameters.Add("$symbol", SqliteType.Text);
        var detailAsset = detail.Parameters.Add("$symbol", SqliteType.Text);
        var kind = action.Parameters.Add("$kind", SqliteType.Integer);
        var survivor = action.Parameters.Add("$survivor", SqliteType.Integer);
        var position = detail.Parameters.Add("$position", SqliteType.Integer);
        foreach (var row in batch.Assets)
        {
            token.ThrowIfCancellationRequested();
            asset.Value = detailAsset.Value = row.Symbol;
            kind.Value = (int)row.Action;
            survivor.Value = (object?)row.SurvivingId ?? DBNull.Value;
            action.ExecuteNonQuery();
            foreach (int id in row.AffectedIds)
            {
                token.ThrowIfCancellationRequested();
                position.Value = id;
                detail.ExecuteNonQuery();
            }
        }
        return sequence;
    }

    internal static ImportConflict Conflict(IEnumerable<CommittedImportBatch> forAsset, string digest, string scope,
        DateTimeOffset start, DateTimeOffset end, Guid? parent)
    {
        CommittedImportBatch? latest = null;
        bool ambiguous = false;
        foreach (var batch in forAsset)
        {
            if (batch.Scope != scope)
                continue;
            if (batch.Digest == digest)
                return ImportConflict.SameFile;
            if (batch.Start > end || batch.End < start)
                continue;
            if (parent is null || batch.Start != start || batch.End != end)
                ambiguous = true;
            if (latest is null || batch.Sequence > latest.Sequence)
                latest = batch;
        }
        if (ambiguous)
            return ImportConflict.Overlap;
        return parent is not null && latest?.Id != parent ? ImportConflict.InvalidCorrection : ImportConflict.None;
    }

    internal static ILookup<string, CommittedImportBatch> ByAsset(IEnumerable<CommittedImportBatch> batches) =>
        batches.SelectMany(batch => batch.Assets.Select(asset => (asset.Symbol, Batch: batch)))
            .ToLookup(pair => pair.Symbol, pair => pair.Batch, StringComparer.Ordinal);

    internal static void Restore(SqliteConnection connection, SqliteTransaction transaction, WalletImportExtras? extras)
    {
        using (var clear = Command(connection, transaction, """
            DELETE FROM TB_ASSET_QUOTE_SETTINGS;
            DELETE FROM TB_IMPORT_POSITION_IDS;
            DELETE FROM TB_IMPORT_ACTIONS;
            DELETE FROM TB_IMPORT_BATCHES;
            """))
            clear.ExecuteNonQuery();
        if (extras is null)
            return;
        foreach (var quote in extras.Quotes)
            WriteQuote(connection, transaction, quote);
        foreach (var batch in extras.Batches)
            WriteBatch(connection, transaction, batch);
    }

    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
}

internal sealed record WalletImportExtras(ImmutableArray<AssetQuoteSettings> Quotes, ImmutableArray<CommittedImportBatch> Batches);
