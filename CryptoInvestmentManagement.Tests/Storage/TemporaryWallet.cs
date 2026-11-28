using System.Security.Cryptography;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Tests.Storage;

internal sealed class TemporaryWallet : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("CIM-Tests-");

    internal string DatabasePath => PathFor("wallet.db");
    internal WalletDatabase Database => new(DatabasePath);
    internal CoinAppService Service => new(new CoinORM(Database));
    internal string PathFor(string name) => Path.Combine(_directory.FullName, name);
    internal string[] StagingFiles => Directory.GetFiles(_directory.FullName, ".cim-*.partial*");

    internal static SqliteConnection Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    internal static string Fingerprint(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static SqliteConnection CreateLegacy(string path)
    {
        var connection = Open(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            Execute(connection, """
                CREATE TABLE "TB_CRYPTO_COINS" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_TB_CRYPTO_COINS" PRIMARY KEY AUTOINCREMENT,
                    "Symbol" VARCHAR (50) NOT NULL,
                    "Quantity" NUMERIC NOT NULL,
                    "AmountInvested" REAL NOT NULL,
                    "TargetProfitPrice" REAL NOT NULL DEFAULT '0.0'
                )
                """);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        // The test owns this uniquely created directory and its direct contents.
        foreach (var path in Directory.EnumerateFiles(_directory.FullName))
            File.Delete(path);
        _directory.Delete();
    }
}
