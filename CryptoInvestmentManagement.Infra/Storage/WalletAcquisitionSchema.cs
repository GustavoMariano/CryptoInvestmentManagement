using CryptoInvestmentManagement.Domain.Coins;
using Microsoft.Data.Sqlite;
using static CryptoInvestmentManagement.Infra.Storage.WalletSchema;

namespace CryptoInvestmentManagement.Infra.Storage;

internal static class WalletAcquisitionSchema
{
    internal static readonly WalletFeatureSchema.SchemaObject[] Objects =
    [
        new("TB_POSITION_ACQUISITION", "table", $"""
            CREATE TABLE TB_POSITION_ACQUISITION (
                PositionId INTEGER PRIMARY KEY REFERENCES TB_CRYPTO_COINS(Id) ON DELETE CASCADE,
                Acquired TEXT CHECK(Acquired = '0' OR ({DecimalCheck("Acquired")})),
                Sold TEXT CHECK(Sold = '0' OR ({DecimalCheck("Sold")})),
                OutlayUsd TEXT CHECK(OutlayUsd = '0' OR ({DecimalCheck("OutlayUsd")})),
                KnownRemainingUsd TEXT CHECK(KnownRemainingUsd = '0' OR ({DecimalCheck("KnownRemainingUsd")})),
                UnpricedQuantity TEXT CHECK(UnpricedQuantity = '0' OR ({DecimalCheck("UnpricedQuantity")})),
                Estimated INTEGER NOT NULL CHECK(Estimated IN (0, 1)),
                Source TEXT NOT NULL CHECK(length(Source) BETWEEN 1 AND 512)
            ) STRICT
            """),
        new("TR_POSITION_ACQUISITION_EDIT", "trigger", """
            CREATE TRIGGER TR_POSITION_ACQUISITION_EDIT
            AFTER UPDATE OF Symbol, Quantity, AmountInvested ON TB_CRYPTO_COINS
            WHEN old.Symbol IS NOT new.Symbol OR old.Quantity IS NOT new.Quantity OR old.AmountInvested IS NOT new.AmountInvested
            BEGIN
                DELETE FROM TB_POSITION_ACQUISITION WHERE PositionId = new.Id;
            END
            """)
    ];

    internal static void Create(SqliteConnection db, SqliteTransaction tx)
    {
        foreach (var item in Objects)
        {
            using var command = Command(db, tx, item.Sql);
            command.ExecuteNonQuery();
        }
    }

    internal static SortedDictionary<int, PositionAcquisition> Read(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = Command(db, tx, """
            SELECT PositionId, Acquired, Sold, OutlayUsd, Estimated, Source, KnownRemainingUsd, UnpricedQuantity
            FROM TB_POSITION_ACQUISITION ORDER BY PositionId
            """);
        using var rows = command.ExecuteReader();
        var result = new SortedDictionary<int, PositionAcquisition>();
        while (rows.Read())
            result.Add(rows.GetInt32(0), new(Decimal(rows, 1), Decimal(rows, 2), Decimal(rows, 3),
                rows.GetBoolean(4), rows.GetString(5), Decimal(rows, 6), Decimal(rows, 7)));
        return result;
    }

    internal static void Write(SqliteConnection db, SqliteTransaction tx, int id, PositionAcquisition value)
    {
        using var command = Command(db, tx, """
            INSERT INTO TB_POSITION_ACQUISITION (PositionId, Acquired, Sold, OutlayUsd, Estimated, Source, KnownRemainingUsd, UnpricedQuantity)
            VALUES ($id, $acquired, $sold, $outlay, $estimated, $source, $known, $unpriced)
            ON CONFLICT (PositionId) DO UPDATE SET Acquired=excluded.Acquired, Sold=excluded.Sold,
                OutlayUsd=excluded.OutlayUsd, Estimated=excluded.Estimated, Source=excluded.Source,
                KnownRemainingUsd=excluded.KnownRemainingUsd, UnpricedQuantity=excluded.UnpricedQuantity
            """);
        command.Parameters.AddWithValue("$id", id);
        AddDecimal(command, "$acquired", value.AcquiredQuantity);
        AddDecimal(command, "$sold", value.SoldQuantity);
        AddDecimal(command, "$outlay", value.OutlayUsd);
        AddDecimal(command, "$known", value.KnownRemainingUsd);
        AddDecimal(command, "$unpriced", value.UnpricedQuantity);
        command.Parameters.AddWithValue("$estimated", value.Estimated);
        command.Parameters.AddWithValue("$source", value.Source);
        command.ExecuteNonQuery();
    }
}
