using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Storage;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Cache;

public sealed class MarketQuoteCache
{
    private const int ApplicationId = 0x43494D42;
    private const string Fields = "Symbol, Pair, Price, RequestedTicks, RetrievedTicks, ConversionPair, UsdPerUsdt";
    private readonly string _path;

    public MarketQuoteCache(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Use an absolute market cache file path.", nameof(path));
        _path = Path.GetFullPath(path);
    }

    public IReadOnlyList<MarketPrice> Read(IReadOnlySet<string> symbols) => symbols.Count == 0 ? [] : ReadCore(symbols);

    public IReadOnlyList<MarketPrice> ReadAll() => ReadCore(null);

    private IReadOnlyList<MarketPrice> ReadCore(IReadOnlySet<string>? symbols)
    {
        if (!File.Exists(_path))
            return [];

        using var connection = Open(SqliteOpenMode.ReadOnly);
        using var transaction = connection.BeginTransaction(deferred: true);
        CheckSchema(connection, transaction, create: false);
        using var command = Command(connection, transaction, $"SELECT {Fields} FROM BinanceQuotes");
        using var reader = command.ExecuteReader();
        var quotes = new List<MarketPrice>();
        while (reader.Read())
        {
            if ((symbols is null || symbols.Contains(reader.GetString(0))) && ReadPrice(reader) is { } quote)
                quotes.Add(quote);
        }
        return quotes;
    }

    public void Save(IReadOnlyCollection<MarketPrice> prices)
    {
        if (prices.Count == 0)
            return;
        if (prices.Any(price => !price.IsValid))
            throw new ArgumentException("The cache accepts only valid Binance quotes.", nameof(prices));

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var connection = Open(SqliteOpenMode.ReadWriteCreate);
        using var transaction = connection.BeginTransaction(deferred: false);
        CheckSchema(connection, transaction, create: true);
        using var find = Command(connection, transaction, $"SELECT {Fields} FROM BinanceQuotes WHERE Symbol = $symbol");
        var findSymbol = find.Parameters.Add("$symbol", SqliteType.Text);
        using var command = Command(connection, transaction, $"""
            INSERT INTO BinanceQuotes ({Fields})
            VALUES ($symbol, $pair, $price, $requested, $retrieved, $conversion, $rate)
            ON CONFLICT (Symbol) DO UPDATE SET
                Pair = excluded.Pair, Price = excluded.Price, RequestedTicks = excluded.RequestedTicks,
                RetrievedTicks = excluded.RetrievedTicks, ConversionPair = excluded.ConversionPair,
                UsdPerUsdt = excluded.UsdPerUsdt
            WHERE $repair OR excluded.RequestedTicks > BinanceQuotes.RequestedTicks OR
                (excluded.RequestedTicks = BinanceQuotes.RequestedTicks AND excluded.RetrievedTicks > BinanceQuotes.RetrievedTicks)
            """);
        var symbol = command.Parameters.Add("$symbol", SqliteType.Text);
        var pair = command.Parameters.Add("$pair", SqliteType.Text);
        var priceText = command.Parameters.Add("$price", SqliteType.Text);
        var requested = command.Parameters.Add("$requested", SqliteType.Integer);
        var retrieved = command.Parameters.Add("$retrieved", SqliteType.Integer);
        var conversion = command.Parameters.Add("$conversion", SqliteType.Text);
        var rate = command.Parameters.Add("$rate", SqliteType.Text);
        var repair = command.Parameters.Add("$repair", SqliteType.Integer);
        foreach (var quote in prices)
        {
            findSymbol.Value = quote.Symbol;
            using (var reader = find.ExecuteReader())
                repair.Value = reader.Read() && ReadPrice(reader) is null ? 1 : 0;

            symbol.Value = quote.Symbol;
            pair.Value = quote.Pair;
            priceText.Value = DecimalTextConverter.Format(quote.Price);
            requested.Value = quote.RequestedAtUtc.UtcTicks;
            retrieved.Value = quote.RetrievedAtUtc.UtcTicks;
            conversion.Value = (object?)quote.ConversionPair ?? DBNull.Value;
            rate.Value = quote.UsdPerUsdt is decimal value ? DecimalTextConverter.Format(value) : DBNull.Value;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static MarketPrice? ReadPrice(SqliteDataReader reader)
    {
        try
        {
            var price = new MarketPrice(reader.GetString(0), reader.GetString(1),
                DecimalTextConverter.ReadCanonical(reader.GetString(2)),
                new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : DecimalTextConverter.ReadCanonical(reader.GetString(6)));
            return price.IsValid ? price : null;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static void CheckSchema(SqliteConnection connection, SqliteTransaction transaction, bool create)
    {
        using var app = Command(connection, transaction, "PRAGMA application_id");
        using var version = Command(connection, transaction, "PRAGMA user_version");
        var id = (long?)app.ExecuteScalar();
        var currentVersion = (long?)version.ExecuteScalar();
        if (id == ApplicationId && currentVersion == 1)
            return;

        using var tables = Command(connection, transaction, "SELECT count(*) FROM sqlite_schema");
        if (!create || id != 0 || currentVersion != 0 || (long?)tables.ExecuteScalar() != 0)
            throw new InvalidDataException("The file is not a supported Binance quote cache.");

        using var schema = Command(connection, transaction, $"""
            CREATE TABLE BinanceQuotes (
                Symbol TEXT PRIMARY KEY NOT NULL, Pair TEXT NOT NULL, Price TEXT NOT NULL,
                RequestedTicks INTEGER NOT NULL, RetrievedTicks INTEGER NOT NULL,
                ConversionPair TEXT, UsdPerUsdt TEXT
            ) STRICT;
            PRAGMA application_id = {ApplicationId};
            PRAGMA user_version = 1;
            """);
        schema.ExecuteNonQuery();
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        if (File.Exists(_path) && (File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose a regular market cache file.");

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path, Mode = mode, Pooling = false, DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            using var safety = connection.CreateCommand();
            safety.CommandText = "PRAGMA trusted_schema = OFF";
            safety.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}
