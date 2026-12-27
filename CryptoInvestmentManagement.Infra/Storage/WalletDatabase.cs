using System.Diagnostics;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Files;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CryptoInvestmentManagement.Infra.Storage;

public sealed class WalletDatabase
{
    private const int SqliteReadOnlyRecovery = 264;
    private const int SqliteReadOnlyRollback = 776;
    private readonly DbContextOptions<CryptoInvestmentManagementDBContext> _options;
    private readonly LocalDiagnosticLog? _diagnostics;

    public WalletDatabase(string databasePath, LocalDiagnosticLog? diagnostics = null)
    {
        DatabasePath = NormalizeFilePath(databasePath);
        _diagnostics = diagnostics;
        _options = new DbContextOptionsBuilder<CryptoInvestmentManagementDBContext>()
            .UseSqlite(ConnectionString(DatabasePath, SqliteOpenMode.ReadWrite))
            .Options;
    }

    public static string DefaultPath => Path.Combine(LocalPaths.Root, "Data", "CIM.db");

    public string DatabasePath { get; }
    public string AutomaticBackupDirectory => DatabasePath + ".cim-backups";
    public bool Exists => FileExists(DatabasePath);

    public void ValidateCurrent()
    {
        RequireExistingFile(DatabasePath);
        using var access = AcquireAccess();
        ReadSource(DatabasePath);
    }

    public void ValidateOrUpgrade()
    {
        RequireExistingFile(DatabasePath);
        using var access = AcquireAccess();
        try
        {
            using var source = Open(DatabasePath, SqliteOpenMode.ReadOnly);
            using var snapshot = source.BeginTransaction(deferred: true);
            if (WalletSchema.CheckSchema(source, snapshot, legacy: false, allowPrevious: true).Version == WalletSchema.CurrentVersion)
            {
                WalletSchema.Read(source, snapshot);
                return;
            }
        }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode is SqliteReadOnlyRecovery or SqliteReadOnlyRollback)
        {
            // Recover an interrupted transaction on the writable connection under the application lock.
        }

        using var target = Open(DatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = target.BeginTransaction(deferred: false);
        if (WalletSchema.CheckSchema(target, transaction, legacy: false, allowPrevious: true).Version != WalletSchema.CurrentVersion)
        {
            BackupForMutation("pre-v5", WalletSchema.Read(target, transaction, allowPrevious: true));
            WalletSchema.Upgrade(target, transaction);
            AdvanceRevision(access);
        }
        else
            WalletSchema.Read(target, transaction);
        transaction.Commit();
    }

    public void InitializeNew()
    {
        using var access = AcquireAccess(createDirectory: true);
        if (Exists)
        {
            ReadSource(DatabasePath, allowPrevious: true);
            return;
        }

        AdvanceRevision(access);
        CreateWallet(DatabasePath);
    }

    public void ImportLegacy(string sourcePath)
    {
        var source = DistinctPath(sourcePath);
        RequireExistingFile(source);
        using var access = AcquireAccess(createDirectory: true);
        RequireNewDestination(DatabasePath);

        var snapshot = ReadSource(source, legacy: true);
        AdvanceRevision(access);
        CreateWallet(DatabasePath, snapshot);
    }

    public void CreateBackup(string destinationPath) =>
        CreateBackup(destinationPath, overwrite: false);

    public void CreateBackup(string destinationPath, bool overwrite) =>
        RunMaintenance(DiagnosticEvent.Backup, () => Backup(destinationPath, overwrite));

    private void Backup(string destinationPath, bool overwrite)
    {
        var destination = DistinctPath(destinationPath);
        RequireExistingFile(DatabasePath);
        RequireNewDestination(destination, overwrite);
        using var access = AcquireAccess();
        CopyWallet(DatabasePath, destination, allowPrevious: true, overwrite: overwrite);
    }

    private static void CopyWallet(string sourcePath, string destination, WalletSnapshot? expected = null,
        bool allowPrevious = false, bool overwrite = false)
    {
        using var source = Open(sourcePath, SqliteOpenMode.ReadOnly);
        PromoteStagingFile(destination, staging =>
        {
            source.BackupDatabase(staging);
            using var journalMode = staging.CreateCommand();
            journalMode.CommandText = "PRAGMA journal_mode = DELETE";
            if (!string.Equals(journalMode.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The SQLite backup could not be finalized as a standalone file.");
        }, expected, allowPrevious, overwrite);
    }

    // The caller holds the application lock and a reserved SQLite write transaction,
    // with all writes still pending. A separate read connection copies committed pages.
    internal string BackupForMutation(string purpose, WalletSnapshot expected)
    {
        var directory = Directory.CreateDirectory(AutomaticBackupDirectory);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The automatic wallet backup directory must not be a file link.");
        var path = Path.Combine(directory.FullName, $"{purpose}-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.db");
        CopyWallet(DatabasePath, path, expected, allowPrevious: true);
        return path;
    }

    public void ValidateBackup(string backupPath) => InspectBackup(backupPath);

    public WalletBackupInfo InspectBackup(string backupPath)
    {
        var backup = DistinctPath(backupPath);
        RequireExistingFile(backup);
        using var protectBackup = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var connection = Open(backup, SqliteOpenMode.ReadOnly);
        using var transaction = connection.BeginTransaction(deferred: true);
        var snapshot = WalletSchema.Read(connection, transaction, allowPrevious: true);
        return new WalletBackupInfo(WalletSchema.GetVersion(connection, transaction), snapshot.Positions.Count,
            snapshot.Extras?.Goals.Count ?? 0, snapshot.Extras?.History.Count ?? 0)
        {
            ImportBatchCount = snapshot.Import?.Batches.Length ?? 0,
            ManualAssetCount = snapshot.Import?.Quotes.Count(quote =>
                quote.Mode == CryptoInvestmentManagement.Domain.Finance.AssetQuoteMode.ManualOnly) ?? 0
        };
    }

    public void RestoreBackup(string backupPath) =>
        RunMaintenance(DiagnosticEvent.Restore, () => Restore(backupPath, requireNewDestination: false));

    public void RestoreBackupToNewWallet(string backupPath) =>
        RunMaintenance(DiagnosticEvent.Restore, () => Restore(backupPath, requireNewDestination: true));

    private void Restore(string backupPath, bool requireNewDestination)
    {
        var backup = DistinctPath(backupPath);
        RequireExistingFile(backup);
        using var access = AcquireAccess(createDirectory: true);
        if (requireNewDestination)
            RequireNewDestination(DatabasePath);
        // The backup itself must remain read-only, including when Windows opens it through another hard link.
        using var protectBackup = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read);
        var snapshot = ReadSource(backup, allowPrevious: true);

        if (!Exists)
        {
            AdvanceRevision(access);
            if (snapshot.Import is not null)
                CopyWallet(backup, DatabasePath, expected: snapshot);
            else
                CreateWallet(DatabasePath, snapshot);
            return;
        }

        using var target = Open(DatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = target.BeginTransaction(deferred: false);
        var layout = WalletSchema.CheckSchema(target, transaction, legacy: false, allowPrevious: true);
        if (layout.Version != WalletSchema.CurrentVersion)
        {
            BackupForMutation("pre-v5", WalletSchema.Read(target, transaction, allowPrevious: true));
            WalletSchema.Upgrade(target, transaction);
        }
        var previous = WalletSchema.Read(target, transaction);
        AdvanceRevision(access);
        if (!SameContents(previous, snapshot))
        {
            WalletSchema.Write(target, transaction, snapshot, previous.HasHistoricalColumn);
            if (!SameContents(WalletSchema.Read(target, transaction), snapshot))
                throw new InvalidDataException("The restored data does not match the validated backup.");
        }
        transaction.Commit();
    }

    private void RunMaintenance(DiagnosticEvent operation, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            _diagnostics?.TryWrite(operation, error);
            throw;
        }
    }

    internal CryptoInvestmentManagementDBContext CreateContext()
    {
        RequireExistingFile(DatabasePath);
        var context = new CryptoInvestmentManagementDBContext(_options);
        try
        {
            context.Database.OpenConnection();
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            DisableTrustedSchema(connection);
            WalletSchema.CheckSchema(connection, transaction: null, legacy: false, allowPrevious: true);
            return context;
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    internal T WithFeatures<T>(bool write, Func<SqliteConnection, SqliteTransaction, T> operation) =>
        WithFeatures(write, (connection, transaction, _) => operation(connection, transaction));

    internal T WithFeatures<T>(bool write, Func<SqliteConnection, SqliteTransaction, WalletLayout, T> operation,
        bool allowPrevious = false)
    {
        RequireExistingFile(DatabasePath);
        using var connection = Open(DatabasePath, write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly);
        using var transaction = connection.BeginTransaction(deferred: !write);
        var layout = WalletSchema.CheckSchema(connection, transaction, legacy: false, allowPrevious);
        var result = operation(connection, transaction, layout);
        transaction.Commit();
        return result;
    }

    internal FileStream AcquireAccess(bool createDirectory = false)
    {
        if (createDirectory)
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);

        try
        {
            var lockPath = DatabasePath + ".cim-lock";
            _ = FileExists(lockPath);
            return File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new IOException("The wallet is in use or its directory is unavailable.", exception);
        }
    }

    internal WalletRevision ReadRevision(FileStream access)
    {
        if (access.Length == 0)
            return new WalletRevision(RevisionPath, Guid.Empty);
        if (access.Length != 16)
            return new WalletRevision(RevisionPath, AdvanceRevision(access));

        Span<byte> bytes = stackalloc byte[16];
        access.Position = 0;
        access.ReadExactly(bytes);
        return new WalletRevision(RevisionPath, new Guid(bytes));
    }

    internal static Guid AdvanceRevision(FileStream access)
    {
        // Persist the invalidation while holding the wallet lock, before a subsequent commit can become visible.
        var revision = Guid.NewGuid();
        Span<byte> bytes = stackalloc byte[16];
        revision.TryWriteBytes(bytes);
        access.Position = 0;
        access.Write(bytes);
        access.SetLength(bytes.Length);
        access.Flush(flushToDisk: true);
        return revision;
    }

    private string RevisionPath => OperatingSystem.IsWindows() ? DatabasePath.ToUpperInvariant() : DatabasePath;

    private static void CreateWallet(string path, WalletSnapshot? snapshot = null) =>
        PromoteStagingFile(path, staging =>
        {
            using var transaction = staging.BeginTransaction(deferred: false);
            var retainHistoricalColumn = snapshot?.HasHistoricalColumn == true;
            WalletSchema.Create(staging, transaction, retainHistoricalColumn);
            if (snapshot is not null)
                WalletSchema.Write(staging, transaction, snapshot, retainHistoricalColumn);
            transaction.Commit();
        }, snapshot);

    private static void PromoteStagingFile(string destination, Action<SqliteConnection> populate,
        WalletSnapshot? expected = null, bool allowPrevious = false, bool overwrite = false)
    {
        RequireNewDestination(destination, overwrite);
        var path = Path.Combine(Path.GetDirectoryName(destination)!, $".cim-{Guid.NewGuid():N}.partial");
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            // Reserve an owned staging file beside the destination for atomic promotion.
        }

        try
        {
            using (var staging = Open(path, SqliteOpenMode.ReadWrite))
                populate(staging);

            var actual = ReadSource(path, allowPrevious: allowPrevious);
            if (expected is not null && !SameContents(actual, expected))
                throw new InvalidDataException("The staged wallet does not match the source data.");

            RequireNewDestination(destination, overwrite);
            File.Move(path, destination, overwrite);
        }
        catch
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                try
                {
                    File.Delete(path + suffix);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning("Could not remove a temporary wallet file: {0}", cleanup.GetType().Name);
                }
            }
            throw;
        }
    }

    private static WalletSnapshot ReadSource(string path, bool legacy = false, bool allowPrevious = false)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var transaction = connection.BeginTransaction(deferred: true);
        return WalletSchema.Read(connection, transaction, legacy, allowPrevious);
    }

    private static bool SameContents(WalletSnapshot left, WalletSnapshot right)
    {
        if (left.Sequence != right.Sequence || !left.Positions.SequenceEqual(right.Positions) ||
            !SameImportContents(left.Import, right.Import))
            return false;
        if (right.Extras is null)
            return left.Extras is null || (left.Extras.History.Count == 0 &&
                left.Extras.Goals.Count == right.Positions.Count(position => position.TargetProfitPrice > 0m) &&
                left.Extras.Goals.All(goal => goal.IsLegacy));
        if (left.Extras is not { } actual || !actual.Goals.SequenceEqual(right.Extras.Goals) ||
            actual.History.Count != right.Extras.History.Count)
            return false;

        return actual.History.Zip(right.Extras.History).All(pair => pair.First.StartOrder == pair.Second.StartOrder &&
            pair.First.Snapshot.Summary == pair.Second.Snapshot.Summary &&
            pair.First.Snapshot.Positions.SequenceEqual(pair.Second.Snapshot.Positions));
    }

    private static bool SameImportContents(WalletImportExtras? left, WalletImportExtras? right)
    {
        if (left is null || right is null)
        {
            var present = left ?? right;
            return present is null || (present.Quotes.IsEmpty && present.Batches.IsEmpty);
        }
        return left.Quotes.SequenceEqual(right.Quotes) && left.Batches.Length == right.Batches.Length &&
            left.Batches.Zip(right.Batches).All(pair =>
                (pair.First with { Assets = [] }) == (pair.Second with { Assets = [] }) &&
                pair.First.Assets.Length == pair.Second.Assets.Length &&
                pair.First.Assets.Zip(pair.Second.Assets).All(asset =>
                    (asset.First with { AffectedIds = [] }) == (asset.Second with { AffectedIds = [] }) &&
                    asset.First.AffectedIds.SequenceEqual(asset.Second.AffectedIds)));
    }

    internal static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(ConnectionString(path, mode));
        try
        {
            connection.Open();
            DisableTrustedSchema(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void DisableTrustedSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA trusted_schema = OFF";
        command.ExecuteNonQuery();
    }

    private static string ConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2, ForeignKeys = true }.ToString();

    private string DistinctPath(string path)
    {
        var normalized = NormalizeFilePath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normalized, DatabasePath, comparison))
            throw new ArgumentException("Choose a different file from the active wallet.", nameof(path));
        return normalized;
    }

    private static string NormalizeFilePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Supply an absolute path to a wallet file.", nameof(path));
        return Path.GetFullPath(path);
    }

    private static void RequireExistingFile(string path)
    {
        if (!FileExists(path))
            throw new FileNotFoundException("The wallet file could not be found.", path);
    }

    private static void RequireNewDestination(string path, bool overwrite = false)
    {
        if (FileExists(path) && !overwrite)
            throw new IOException("The destination file already exists.");
        if (FileExists(path + "-wal") || FileExists(path + "-shm") || FileExists(path + "-journal"))
            throw new IOException("The destination has SQLite recovery files. Preserve them and choose a different location.");
    }

    private static bool FileExists(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Choose a regular wallet file, without a file link.");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}

public sealed record WalletBackupInfo(int SchemaVersion, int PositionCount, int GoalCount, int HistoryCount)
{
    public int ImportBatchCount { get; init; }
    public int ManualAssetCount { get; init; }
}

/// <summary>An opaque revision of the wallet state used for a portfolio assessment.</summary>
public readonly record struct WalletRevision
{
    internal WalletRevision(string storageIdentity, Guid value)
    {
        StorageIdentity = storageIdentity;
        Value = value;
    }

    private string StorageIdentity { get; }
    private Guid Value { get; }
}
