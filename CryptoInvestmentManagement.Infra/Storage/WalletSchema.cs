using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Infra.Storage;

internal static class WalletSchema
{
    internal const string TableName = "TB_CRYPTO_COINS";
    private const int ApplicationId = 0x43494D32;
    internal const int CurrentVersion = 3;

    private static readonly string TableSql = $"""
        CREATE TABLE TB_CRYPTO_COINS (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT CHECK (Id BETWEEN 1 AND 2147483647),
            Symbol TEXT NOT NULL CHECK (length(trim(Symbol, char(9, 10, 11, 12, 13, 32))) > 0 AND instr(Symbol, char(0)) = 0),
            Quantity TEXT NOT NULL CHECK ({DecimalCheck("Quantity")}),
            AmountInvested TEXT NOT NULL CHECK ({DecimalCheck("AmountInvested")}),
            TargetProfitPrice TEXT NOT NULL DEFAULT '0' CHECK ({DecimalCheck("TargetProfitPrice", signed: true)})
        ) STRICT
        """;

    // Historical column retained only when present in a v2 wallet or restored backup.
    private const string RetiredColumn = """
        MarketAssetId TEXT CHECK (MarketAssetId IS NULL OR
            (length(MarketAssetId) BETWEEN 1 AND 16 AND MarketAssetId NOT GLOB '*[^0-9]*'
             AND MarketAssetId NOT GLOB '0*' AND instr(MarketAssetId, char(0)) = 0))
        """;
    private static readonly string VersionTwoSql =
        $"{TableSql[..TableSql.LastIndexOf(')')].TrimEnd()},\n    {RetiredColumn}\n) STRICT";
    private static readonly string AugmentedTableSql =
        TableSql.Insert(TableSql.LastIndexOf(')'), $", {RetiredColumn}");

    private static string DecimalCheck(string column, bool signed = false)
    {
        var maximumCoefficient = DecimalTextConverter.Format(decimal.MaxValue);
        var coefficient = $"ltrim(replace(ltrim({column}, '-'), '.', ''), '0')";
        var characters = signed ? "0-9.-" : "0-9.";
        var excludedZero = signed ? "-0" : "0";
        var maximumLength = signed ? 31 : 30;

        // Equal-length digit strings can be compared lexically without converting them to SQLite REAL.
        return $"""
            length({column}) BETWEEN 1 AND {maximumLength} AND {column} <> '{excludedZero}'
            AND {column} NOT GLOB '*[^{characters}]*' AND json_valid('[' || {column} || ']')
            AND (instr({column}, '.') = 0 OR (length({column}) - instr({column}, '.') <= 28 AND substr({column}, -1) <> '0'))
            AND (length({coefficient}) < 29 OR (length({coefficient}) = 29 AND {coefficient} <= '{maximumCoefficient}' COLLATE BINARY))
            """;
    }

    internal static void Create(SqliteConnection connection, SqliteTransaction transaction, bool retainHistoricalColumn)
    {
        using var command = Command(connection, transaction,
            $"{(retainHistoricalColumn ? VersionTwoSql : TableSql)}; PRAGMA application_id = {ApplicationId}; PRAGMA user_version = {CurrentVersion};");
        command.ExecuteNonQuery();
    }

    internal static int GetVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = Command(connection, transaction, "PRAGMA user_version");
        return Convert.ToInt32(command.ExecuteScalar());
    }

    internal static void Upgrade(SqliteConnection connection, SqliteTransaction transaction)
    {
        Read(connection, transaction, allowPrevious: true);
        // Both layouts already contain the complete financial schema. No position is rewritten.
        using var command = Command(connection, transaction, $"PRAGMA user_version = {CurrentVersion}");
        command.ExecuteNonQuery();
        CheckSchema(connection, transaction, legacy: false);
    }

    internal static WalletSnapshot Read(SqliteConnection connection, SqliteTransaction transaction,
        bool legacy = false, bool allowPrevious = false)
    {
        var layout = CheckSchema(connection, transaction, legacy, allowPrevious);
        using (var check = Command(connection, transaction, "PRAGMA integrity_check(1)"))
        {
            if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
                throw new InvalidDataException("SQLite reported that the wallet failed its integrity check.");
        }

        var positions = new List<StoredPosition>();
        using (var select = Command(connection, transaction,
                   $"SELECT Id, Symbol, Quantity, AmountInvested, TargetProfitPrice, {(layout.HasHistoricalColumn ? "MarketAssetId" : "NULL")} FROM TB_CRYPTO_COINS ORDER BY Id"))
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetValue(0) is not long id || id is < 1 or > int.MaxValue ||
                    reader.GetValue(1) is not string symbol || string.IsNullOrWhiteSpace(symbol) || symbol.Contains('\0'))
                    throw new InvalidDataException("The wallet contains an invalid position identifier or symbol.");

                var quantity = ReadDecimal(reader, 2, legacy);
                var capital = ReadDecimal(reader, 3, legacy);
                var target = ReadDecimal(reader, 4, legacy);
                if (quantity <= 0m || capital <= 0m)
                    throw new InvalidDataException("The wallet contains a non-positive quantity or invested amount.");

                positions.Add(new StoredPosition((int)id, symbol, quantity, capital, target,
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        using var sequence = Command(connection, transaction, "SELECT seq FROM sqlite_sequence WHERE name = 'TB_CRYPTO_COINS'");
        using var sequences = sequence.ExecuteReader();
        var highWaterMark = positions.Count == 0 ? 0 : positions[^1].Id;
        if (sequences.Read())
        {
            if (sequences.GetValue(0) is not long stored || stored is < 0 or > int.MaxValue || sequences.Read())
                throw new InvalidDataException("The wallet contains an invalid position sequence.");

            highWaterMark = Math.Max(highWaterMark, (int)stored);
        }

        return new WalletSnapshot(positions, highWaterMark, layout.HasHistoricalColumn);
    }

    internal static void Write(SqliteConnection connection, SqliteTransaction transaction, WalletSnapshot snapshot,
        bool targetHasHistoricalColumn)
    {
        if (!targetHasHistoricalColumn && snapshot.HasHistoricalColumn)
        {
            using var augment = Command(connection, transaction, $"ALTER TABLE {TableName} ADD COLUMN {RetiredColumn}");
            augment.ExecuteNonQuery();
            targetHasHistoricalColumn = true;
        }

        using (var clear = Command(connection, transaction,
                   "DELETE FROM TB_CRYPTO_COINS; DELETE FROM sqlite_sequence WHERE name = 'TB_CRYPTO_COINS';"))
            clear.ExecuteNonQuery();

        var fields = targetHasHistoricalColumn ? ", MarketAssetId" : "";
        var values = targetHasHistoricalColumn ? ", $historical" : "";
        using var insert = Command(connection, transaction, $"""
            INSERT INTO TB_CRYPTO_COINS (Id, Symbol, Quantity, AmountInvested, TargetProfitPrice{fields})
            VALUES ($id, $symbol, $quantity, $capital, $target{values})
            """);
        var id = insert.Parameters.Add("$id", SqliteType.Integer);
        var symbol = insert.Parameters.Add("$symbol", SqliteType.Text);
        var quantity = insert.Parameters.Add("$quantity", SqliteType.Text);
        var capital = insert.Parameters.Add("$capital", SqliteType.Text);
        var target = insert.Parameters.Add("$target", SqliteType.Text);
        var historical = targetHasHistoricalColumn ? insert.Parameters.Add("$historical", SqliteType.Text) : null;

        foreach (var position in snapshot.Positions)
        {
            id.Value = position.Id;
            symbol.Value = position.Symbol;
            quantity.Value = DecimalTextConverter.Format(position.Quantity);
            capital.Value = DecimalTextConverter.Format(position.AmountInvested);
            target.Value = DecimalTextConverter.Format(position.TargetProfitPrice);
            if (historical is not null)
                historical.Value = (object?)position.HistoricalAssetId ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }

        using var sequence = Command(connection, transaction, """
            DELETE FROM sqlite_sequence WHERE name = 'TB_CRYPTO_COINS';
            INSERT INTO sqlite_sequence (name, seq) VALUES ('TB_CRYPTO_COINS', $sequence);
            """);
        sequence.Parameters.AddWithValue("$sequence", snapshot.Sequence);
        sequence.ExecuteNonQuery();
    }

    private static decimal ReadDecimal(SqliteDataReader reader, int ordinal, bool legacy) =>
        legacy ? DecimalTextConverter.ReadLegacy(reader.GetValue(ordinal))
               : DecimalTextConverter.ReadCanonical(reader.GetString(ordinal));

    internal static WalletLayout CheckSchema(SqliteConnection connection, SqliteTransaction? transaction,
        bool legacy, bool allowPrevious = false)
    {
        using var appId = Command(connection, transaction, "PRAGMA application_id");
        var actualApp = (long?)appId.ExecuteScalar();
        var actualVersion = GetVersion(connection, transaction);
        var supportedVersion = legacy ? actualVersion == 0
            : actualVersion == CurrentVersion || (allowPrevious && actualVersion is 1 or 2);
        if (actualApp != (legacy ? 0 : ApplicationId) || !supportedVersion)
            throw new InvalidDataException(legacy
                ? "Select an unversioned legacy CIM wallet."
                : "This wallet version is incompatible. Preserve the file and use a supported wallet or import it as legacy into a new location.");

        string sql;
        using (var schema = Command(connection, transaction,
                   "SELECT name, type, sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'"))
        using (var objects = schema.ExecuteReader())
        {
            if (!objects.Read() || objects.GetString(0) != TableName || objects.GetString(1) != "table")
                throw new InvalidDataException("The file does not contain the expected CIM wallet table.");
            sql = objects.GetString(2);
            if (objects.Read())
                throw new InvalidDataException("The wallet contains unexpected schema objects.");
        }

        if (legacy)
        {
            CheckLegacyColumns(connection, transaction, sql);
            return new WalletLayout(0, false);
        }

        var normalized = sql.ReplaceLineEndings("\n");
        var clean = normalized == TableSql.ReplaceLineEndings("\n");
        var versionTwo = normalized == VersionTwoSql.ReplaceLineEndings("\n");
        var augmented = normalized == AugmentedTableSql.ReplaceLineEndings("\n");
        var compatible = actualVersion switch
        {
            1 => clean,
            2 => versionTwo,
            _ => clean || versionTwo || augmented
        };
        if (!compatible)
            throw new InvalidDataException("The versioned wallet does not match the CIM schema.");
        return new WalletLayout(actualVersion, versionTwo || augmented);
    }

    private static void CheckLegacyColumns(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        (string Name, string Type)[] expected = [
            ("Id", "INTEGER"), ("Symbol", "VARCHAR(50)"), ("Quantity", "NUMERIC"),
            ("AmountInvested", "REAL"), ("TargetProfitPrice", "REAL")
        ];
        using var columns = Command(connection, transaction, "PRAGMA table_xinfo('TB_CRYPTO_COINS')");
        using var reader = columns.ExecuteReader();
        for (var index = 0; index < expected.Length; index++)
        {
            if (!reader.Read() || reader.GetString(1) != expected[index].Name ||
                !string.Equals(reader.GetString(2).Replace(" ", ""), expected[index].Type, StringComparison.OrdinalIgnoreCase) ||
                reader.GetInt32(3) != 1 || reader.GetInt32(5) != (index == 0 ? 1 : 0) || reader.GetInt32(6) != 0)
                throw new InvalidDataException("The legacy wallet has an incompatible table definition.");
        }

        if (reader.Read() || !sql.Contains("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The legacy wallet has an incompatible table definition.");
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}

internal sealed record StoredPosition(int Id, string Symbol, decimal Quantity, decimal AmountInvested,
    decimal TargetProfitPrice, string? HistoricalAssetId);

internal sealed record WalletSnapshot(IReadOnlyList<StoredPosition> Positions, int Sequence, bool HasHistoricalColumn);

internal readonly record struct WalletLayout(int Version, bool HasHistoricalColumn);
