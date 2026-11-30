using System.Text.Json;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Services.Portfolio;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Services.Diagnostics;

public enum OperationError
{
    Validation, MissingFile, MissingRecord, DestinationExists, AccessDenied, Busy, InvalidData, Storage, Io, Cancelled, Unexpected,
    StaleSnapshot
}

public sealed record OperationFailure(OperationError Kind, Exception Cause)
{
    public static OperationFailure FromException(Exception error)
    {
        if (error is DestinationExistsException)
            return new OperationFailure(OperationError.DestinationExists, error);

        for (var current = error; current is not null; current = current.InnerException)
        {
            var kind = current switch
            {
                OperationCanceledException => OperationError.Cancelled,
                PortfolioSnapshotOutdatedException or WalletRevisionMismatchException => OperationError.StaleSnapshot,
                InvalidDataException or JsonException => OperationError.InvalidData,
                FileNotFoundException or DirectoryNotFoundException => OperationError.MissingFile,
                UnauthorizedAccessException => OperationError.AccessDenied,
                ArgumentException => OperationError.Validation,
                SqliteException sqlite => sqlite.SqliteErrorCode switch
                {
                    SQLitePCL.raw.SQLITE_BUSY or SQLitePCL.raw.SQLITE_LOCKED => OperationError.Busy,
                    SQLitePCL.raw.SQLITE_READONLY or SQLitePCL.raw.SQLITE_PERM => OperationError.AccessDenied,
                    SQLitePCL.raw.SQLITE_NOTADB or SQLitePCL.raw.SQLITE_CORRUPT => OperationError.InvalidData,
                    _ => OperationError.Storage
                },
                IOException io when (io.HResult & 0xFFFF) is 32 or 33 => OperationError.Busy,
                _ => (OperationError?)null
            };

            if (kind is not null)
                return new OperationFailure(kind.Value, error);
        }

        return new OperationFailure(error is IOException ? OperationError.Io : OperationError.Unexpected, error);
    }
}
