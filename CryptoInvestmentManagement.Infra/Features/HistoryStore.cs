using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Features;

public enum HistoryWriteState { Disabled, Recorded, Superseded, WalletChanged, Failed }

public sealed class HistoryStore(WalletDatabase wallet)
{
    private const string SummaryFields = "ReferenceDate, EvaluatedUtcTicks, StartOrder, LocalOffsetMinutes, Invested, Value, Profit, ReturnPercentage, ValuedSubtotal, PositionCount, ValuedCount, Coverage, Stale";
    private const string DetailFields = "ReferenceDate, PositionId, Symbol, MarketPair, Quantity, Invested, AveragePrice, Quote, Value, Profit, ReturnPercentage, QuoteState, QuoteUtcTicks, AmbiguousAsset";

    public IReadOnlyList<HistorySummary> GetSummaries(DateOnly? from = null, DateOnly? through = null) =>
        wallet.WithFeatures(write: false, (connection, transaction) =>
            Array.AsReadOnly(Summaries(connection, transaction, from, through).Select(row => row.Summary).ToArray()));

    public HistorySummary? GetLatest() => wallet.WithFeatures(write: false, (connection, transaction) =>
    {
        var latest = Summaries(connection, transaction, null, null, latest: true);
        return latest.Count == 0 ? null : latest[0].Summary;
    });

    public HistorySnapshot? GetDetails(DateOnly id) => GetSnapshots(id, id).SingleOrDefault();

    public IReadOnlyList<HistorySnapshot> GetSnapshots(DateOnly? from = null, DateOnly? through = null) =>
        wallet.WithFeatures(write: false, (connection, transaction) =>
            Array.AsReadOnly(Read(connection, transaction, from, through).Select(row => row.Snapshot).ToArray()));

    public IReadOnlyList<PositionHistoryPoint> GetPositionSeries(int positionId, DateOnly? from = null, DateOnly? through = null) =>
        wallet.WithFeatures(write: false, (connection, transaction) =>
            ReadSeries(connection, transaction, "PositionId = $key", positionId, from, through));

    public IReadOnlyList<AssetHistoryPoint> GetAssetSeries(string symbol, DateOnly? from = null, DateOnly? through = null)
    {
        var key = MarketPrice.NormalizeSymbol(symbol) ??
            throw new ArgumentException("Enter a valid asset symbol.", nameof(symbol));
        return wallet.WithFeatures(write: false, (connection, transaction) =>
        {
            connection.CreateFunction<string?, string?>("cim_asset_symbol", MarketPrice.NormalizeSymbol, isDeterministic: true);
            var rows = ReadSeries(connection, transaction, "cim_asset_symbol(Symbol) = $key", key, from, through);
            return Array.AsReadOnly(rows.GroupBy(row => (row.Date, row.EvaluatedAtUtc))
                .Select(day => HistoryEvaluation.ForResolvedRows(day.Key.Date, day.Key.EvaluatedAtUtc,
                    day.Select(row => row.Position).ToArray())).OfType<AssetHistoryPoint>().ToArray());
        });
    }

    public HistoryWriteState Record(HistorySnapshot snapshot, long startOrder, CancellationToken cancellation = default,
        WalletRevision? revision = null)
    {
        if (revision is null)
            return RecordCurrent(snapshot, startOrder, cancellation);
        using var access = wallet.AcquireAccess();
        return wallet.ReadRevision(access) == revision
            ? RecordCurrent(snapshot, startOrder, cancellation) : HistoryWriteState.WalletChanged;
    }

    private HistoryWriteState RecordCurrent(HistorySnapshot snapshot, long startOrder, CancellationToken cancellation) =>
        wallet.WithFeatures(write: true, (connection, transaction) =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (!MatchesWallet(connection, transaction, snapshot.Positions))
                return HistoryWriteState.WalletChanged;

            var written = Write(connection, transaction, new StoredHistory(snapshot, startOrder));
            cancellation.ThrowIfCancellationRequested();
            return written ? HistoryWriteState.Recorded : HistoryWriteState.Superseded;
        });

    public int Clear(bool authorized)
    {
        if (!authorized)
            throw new UnauthorizedAccessException("Explicit authorization is required to clear portfolio history.");
        return wallet.WithFeatures(write: true, (connection, transaction) =>
        {
            using var command = WalletSchema.Command(connection, transaction, "DELETE FROM TB_PORTFOLIO_HISTORY");
            return command.ExecuteNonQuery();
        });
    }

    internal static IReadOnlyList<StoredHistory> Read(SqliteConnection connection, SqliteTransaction transaction,
        DateOnly? from = null, DateOnly? through = null)
    {
        var rows = Summaries(connection, transaction, from, through);
        var source = WalletSchema.GetVersion(connection, transaction) >= 5 ? ManualQuoteSource : "NULL";
        using var command = Range(connection, transaction,
            $"SELECT {DetailFields}, {source} FROM TB_PORTFOLIO_HISTORY_POSITIONS AS detail",
            from, through, " ORDER BY ReferenceDate, PositionId");
        using var reader = command.ExecuteReader();
        var details = new Dictionary<DateOnly, List<HistoricalPosition>>();
        while (reader.Read())
        {
            var date = ReadDate(reader.GetString(0));
            if (!details.TryGetValue(date, out var positions))
            {
                positions = [];
                details.Add(date, positions);
            }
            positions.Add(ReadPosition(reader));
        }

        return rows.Select(row =>
        {
            var matching = details.GetValueOrDefault(row.Summary.ReferenceDate) ?? [];
            ValidateDetails(row.Summary, matching);
            return new StoredHistory(new HistorySnapshot(row.Summary, matching.AsReadOnly()), row.StartOrder);
        }).ToArray();
    }

    private static IReadOnlyList<PositionHistoryPoint> ReadSeries(SqliteConnection connection, SqliteTransaction transaction,
        string predicate, object key, DateOnly? from, DateOnly? through)
    {
        using var command = Range(connection, transaction, $"""
            SELECT {DetailFields}, {ManualQuoteSource},
                (SELECT EvaluatedUtcTicks FROM TB_PORTFOLIO_HISTORY WHERE ReferenceDate = detail.ReferenceDate),
                (SELECT LocalOffsetMinutes FROM TB_PORTFOLIO_HISTORY WHERE ReferenceDate = detail.ReferenceDate)
            FROM TB_PORTFOLIO_HISTORY_POSITIONS AS detail
            """, from, through, " ORDER BY ReferenceDate, PositionId", predicate);
        command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();
        var result = new List<PositionHistoryPoint>();
        while (reader.Read())
        {
            var date = ReadDate(reader.GetString(0));
            var time = Utc(reader.GetInt64(15));
            ValidateDate(date, time, reader.GetInt32(16));
            result.Add(new PositionHistoryPoint(date, time, ReadPosition(reader)));
        }
        return result.AsReadOnly();
    }

    private const string ManualQuoteSource = """
        (SELECT Source FROM TB_HISTORY_MANUAL_QUOTES
            WHERE ReferenceDate = detail.ReferenceDate AND PositionId = detail.PositionId)
        """;

    private static HistoricalPosition ReadPosition(SqliteDataReader reader)
    {
        var source = WalletSchema.Text(reader, 14);
        return new(reader.GetInt32(1), reader.GetString(2), source is null ? WalletSchema.Text(reader, 3) : null,
            WalletSchema.Decimal(reader, 4)!.Value, WalletSchema.Decimal(reader, 5),
            WalletSchema.Decimal(reader, 6), WalletSchema.Decimal(reader, 7), WalletSchema.Decimal(reader, 8),
            WalletSchema.Decimal(reader, 9), WalletSchema.Decimal(reader, 10), (HistoryQuoteState)reader.GetInt32(11),
            reader.IsDBNull(12) ? null : Utc(reader.GetInt64(12)), reader.GetBoolean(13))
        { ManualQuoteSource = source };
    }

    internal static bool Write(SqliteConnection connection, SqliteTransaction transaction, StoredHistory row)
    {
        var summary = row.Snapshot.Summary;
        ValidateDetails(summary, row.Snapshot.Positions);
        ValidateDate(summary.ReferenceDate, summary.EvaluatedAtUtc, summary.LocalOffsetMinutes);
        using var upsert = WalletSchema.Command(connection, transaction, $"""
            INSERT INTO TB_PORTFOLIO_HISTORY ({SummaryFields})
            VALUES ($date, $time, $order, $offset, $invested, $value, $profit, $return, $subtotal, $count, $valued, $coverage, $stale)
            ON CONFLICT(ReferenceDate) DO UPDATE SET
                EvaluatedUtcTicks = excluded.EvaluatedUtcTicks, StartOrder = excluded.StartOrder,
                LocalOffsetMinutes = excluded.LocalOffsetMinutes, Invested = excluded.Invested, Value = excluded.Value,
                Profit = excluded.Profit, ReturnPercentage = excluded.ReturnPercentage, ValuedSubtotal = excluded.ValuedSubtotal,
                PositionCount = excluded.PositionCount, ValuedCount = excluded.ValuedCount, Coverage = excluded.Coverage, Stale = excluded.Stale
            WHERE excluded.StartOrder > TB_PORTFOLIO_HISTORY.StartOrder
                AND excluded.EvaluatedUtcTicks >= TB_PORTFOLIO_HISTORY.EvaluatedUtcTicks
            """);
        var date = Format(summary.ReferenceDate);
        upsert.Parameters.AddWithValue("$date", date);
        upsert.Parameters.AddWithValue("$time", summary.EvaluatedAtUtc.UtcTicks);
        upsert.Parameters.AddWithValue("$order", row.StartOrder);
        upsert.Parameters.AddWithValue("$offset", summary.LocalOffsetMinutes);
        WalletSchema.AddDecimal(upsert, "$invested", summary.InvestedUsd);
        WalletSchema.AddDecimal(upsert, "$value", summary.ValueUsd);
        WalletSchema.AddDecimal(upsert, "$profit", summary.ProfitUsd);
        WalletSchema.AddDecimal(upsert, "$return", summary.ReturnPercentage);
        WalletSchema.AddDecimal(upsert, "$subtotal", summary.ValuedSubtotalUsd);
        upsert.Parameters.AddWithValue("$count", summary.PositionCount);
        upsert.Parameters.AddWithValue("$valued", summary.ValuedPositionCount);
        upsert.Parameters.AddWithValue("$coverage", (int)summary.Coverage);
        upsert.Parameters.AddWithValue("$stale", summary.UsesStaleQuotes);
        if (upsert.ExecuteNonQuery() == 0)
            return false;

        using (var clear = WalletSchema.Command(connection, transaction, "DELETE FROM TB_PORTFOLIO_HISTORY_POSITIONS WHERE ReferenceDate = $date"))
        {
            clear.Parameters.AddWithValue("$date", date);
            clear.ExecuteNonQuery();
        }

        using var insert = WalletSchema.Command(connection, transaction, $"""
            INSERT INTO TB_PORTFOLIO_HISTORY_POSITIONS ({DetailFields})
            VALUES ($date, $id, $symbol, $pair, $quantity, $invested, $average, $quote, $value, $profit, $return, $state, $quoteTime, $ambiguous)
            """);
        insert.Parameters.AddWithValue("$date", date);
        foreach (var field in new[] { "$id", "$symbol", "$pair", "$quantity", "$invested", "$average", "$quote",
                     "$value", "$profit", "$return", "$state", "$quoteTime", "$ambiguous" })
            insert.Parameters.AddWithValue(field, DBNull.Value);

        foreach (var position in row.Snapshot.Positions)
        {
            insert.Parameters["$id"].Value = position.PositionId;
            insert.Parameters["$symbol"].Value = position.Symbol;
            insert.Parameters["$pair"].Value = position.ManualQuoteSource is null
                ? (object?)position.MarketPair ?? DBNull.Value : "MANUAL";
            BindDecimal(insert, "$quantity", position.Quantity);
            BindDecimal(insert, "$invested", position.InvestedUsd);
            BindDecimal(insert, "$average", position.AveragePriceUsd);
            BindDecimal(insert, "$quote", position.QuoteUsd);
            BindDecimal(insert, "$value", position.ValueUsd);
            BindDecimal(insert, "$profit", position.ProfitUsd);
            BindDecimal(insert, "$return", position.ReturnPercentage);
            insert.Parameters["$state"].Value = (int)position.QuoteState;
            insert.Parameters["$quoteTime"].Value = (object?)position.QuoteAtUtc?.UtcTicks ?? DBNull.Value;
            insert.Parameters["$ambiguous"].Value = position.IsAmbiguous;
            insert.ExecuteNonQuery();
            if (position.ManualQuoteSource is { } source)
            {
                using var manual = WalletSchema.Command(connection, transaction,
                    "INSERT INTO TB_HISTORY_MANUAL_QUOTES VALUES ($date, $id, $source)");
                manual.Parameters.AddWithValue("$date", date);
                manual.Parameters.AddWithValue("$id", position.PositionId);
                manual.Parameters.AddWithValue("$source", source);
                manual.ExecuteNonQuery();
            }
        }
        return true;
    }

    private static void BindDecimal(SqliteCommand command, string field, decimal? value) =>
        command.Parameters[field].Value = value is decimal number ? DecimalTextConverter.Format(number) : DBNull.Value;

    private static bool MatchesWallet(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<HistoricalPosition> expected)
    {
        using var command = WalletSchema.Command(connection, transaction,
            "SELECT Id, Symbol, Quantity, AmountInvested FROM TB_CRYPTO_COINS ORDER BY Id");
        using var reader = command.ExecuteReader();
        foreach (var position in expected.OrderBy(row => row.PositionId))
        {
            if (!reader.Read() || reader.GetInt32(0) != position.PositionId || reader.GetString(1) != position.Symbol ||
                WalletSchema.Decimal(reader, 2) != position.Quantity || WalletSchema.Decimal(reader, 3) != position.InvestedUsd)
                return false;
        }
        return !reader.Read();
    }

    private static List<(HistorySummary Summary, long StartOrder)> Summaries(SqliteConnection connection, SqliteTransaction transaction,
        DateOnly? from, DateOnly? through, bool latest = false)
    {
        using var command = Range(connection, transaction, $"SELECT {SummaryFields} FROM TB_PORTFOLIO_HISTORY",
            from, through, latest ? " ORDER BY EvaluatedUtcTicks DESC, StartOrder DESC LIMIT 1" : " ORDER BY ReferenceDate");
        using var reader = command.ExecuteReader();
        var rows = new List<(HistorySummary, long)>();
        while (reader.Read())
        {
            var date = ReadDate(reader.GetString(0));
            var evaluated = Utc(reader.GetInt64(1));
            var offset = reader.GetInt32(3);
            ValidateDate(date, evaluated, offset);

            rows.Add((new HistorySummary(date, evaluated, offset, WalletSchema.Decimal(reader, 4),
                WalletSchema.Decimal(reader, 5), WalletSchema.Decimal(reader, 6), WalletSchema.Decimal(reader, 7),
                WalletSchema.Decimal(reader, 8), reader.GetInt32(9), reader.GetInt32(10), (HistoryCoverage)reader.GetInt32(11),
                reader.GetBoolean(12)), reader.GetInt64(2)));
        }
        return rows;
    }

    private static SqliteCommand Range(SqliteConnection connection, SqliteTransaction transaction, string select,
        DateOnly? from, DateOnly? through, string order, string? predicate = null)
    {
        if (from > through)
            throw new ArgumentException("The start of the date range must not follow its end.", nameof(from));

        var filters = new List<string>(3);
        if (predicate is not null)
            filters.Add(predicate);
        if (from.HasValue)
            filters.Add("ReferenceDate >= $from");
        if (through.HasValue)
            filters.Add("ReferenceDate <= $through");
        if (filters.Count > 0)
            select += " WHERE " + string.Join(" AND ", filters);
        var command = WalletSchema.Command(connection, transaction, select + order);
        if (from is DateOnly first)
            command.Parameters.AddWithValue("$from", Format(first));
        if (through is DateOnly last)
            command.Parameters.AddWithValue("$through", Format(last));
        return command;
    }

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly ReadDate(string date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed : throw new InvalidDataException("The wallet contains an invalid history date.");
    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);

    private static void ValidateDate(DateOnly date, DateTimeOffset evaluated, int offset)
    {
        var localTicks = evaluated.UtcTicks + offset * TimeSpan.TicksPerMinute;
        if (evaluated.Offset != TimeSpan.Zero || offset is < -840 or > 840 ||
            localTicks < DateTime.MinValue.Ticks || localTicks > DateTime.MaxValue.Ticks ||
            DateOnly.FromDateTime(new DateTime(localTicks)) != date)
            throw new InvalidDataException("A history snapshot has an inconsistent local date.");
    }

    private static void ValidateDetails(HistorySummary summary, IReadOnlyCollection<HistoricalPosition> positions)
    {
        if (positions.Count != summary.PositionCount ||
            positions.Any(position => position.InvestedUsd is null &&
                (position.AveragePriceUsd.HasValue || position.ProfitUsd.HasValue || position.ReturnPercentage.HasValue)) ||
            (positions.Any(position => position.InvestedUsd is null) &&
                (summary.InvestedUsd.HasValue || summary.ProfitUsd.HasValue || summary.ReturnPercentage.HasValue)) ||
            positions.Count(position => position.ValueUsd.HasValue) != summary.ValuedPositionCount ||
            positions.Any(position => position.ValueUsd.HasValue && position.QuoteState == HistoryQuoteState.Stale) != summary.UsesStaleQuotes ||
            HistoryEvaluation.Coverage(summary.PositionCount, summary.ValuedPositionCount, summary.ValueUsd) != summary.Coverage)
            throw new InvalidDataException("A history snapshot does not match its position details.");
    }
}

internal sealed record StoredHistory(HistorySnapshot Snapshot, long StartOrder);
