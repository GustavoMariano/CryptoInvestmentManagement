using System.Text.Json;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Diagnostics;

public sealed class DiagnosticsTests
{
    [Fact]
    public void LogRecordsUtcAndTypedCauseWithoutSensitiveMessagesOrPaths()
    {
        using var files = new TemporaryWallet();
        var clock = new ControlledClock();
        var log = new LocalDiagnosticLog(Path.GetDirectoryName(files.DatabasePath)!, clock);
        var error = new IOException("SYNTHETIC PRIVATE SYMBOL 12345.678 " + files.DatabasePath,
            new InvalidOperationException("synthetic-credential-value"));

        Assert.True(log.TryWrite(DiagnosticEvent.MarketRefresh, error, reason: 10, httpStatus: 429));
        var line = Assert.Single(File.ReadAllLines(files.PathFor("cim.log")));
        using var json = JsonDocument.Parse(line);
        var item = json.RootElement;
        Assert.Equal(clock.GetUtcNow(), item.GetProperty("atUtc").GetDateTimeOffset());
        Assert.Equal("MarketRefresh", item.GetProperty("operation").GetString());
        Assert.Equal(429, item.GetProperty("httpStatus").GetInt32());
        Assert.Equal(["IOException", "InvalidOperationException"],
            item.GetProperty("causes").EnumerateArray().Select(cause => cause.GetProperty("Type").GetString()));
        Assert.DoesNotContain("PRIVATE", line);
        Assert.DoesNotContain("12345.678", line);
        Assert.DoesNotContain("credential", line);
        Assert.DoesNotContain("wallet.db", line);
    }

    [Fact]
    public void BoundedLogRetainsAtMostThreeFilesAndKeepsWholeJsonRecords()
    {
        using var files = new TemporaryWallet();
        var folder = Path.GetDirectoryName(files.DatabasePath)!;
        var log = new LocalDiagnosticLog(folder, new ControlledClock(), maximumBytes: 512);
        for (var index = 1; index <= 40; index++)
            Assert.True(log.TryWrite(DiagnosticEvent.Export, new IOException("synthetic"), reason: index));

        var logs = Directory.GetFiles(folder, "*.log");
        Assert.Equal(3, logs.Length);
        Assert.All(logs, file =>
        {
            Assert.InRange(new FileInfo(file).Length, 1, 512);
            Assert.All(File.ReadAllLines(file), line =>
            {
                using var json = JsonDocument.Parse(line);
                Assert.Equal("Export", json.RootElement.GetProperty("operation").GetString());
            });
        });
        using var newest = JsonDocument.Parse(File.ReadAllLines(files.PathFor("cim.log"))[^1]);
        Assert.Equal(40, newest.RootElement.GetProperty("reason").GetInt32());
    }

    [Fact]
    public async Task ConcurrentDiagnosticsKeepCompleteRecords()
    {
        using var files = new TemporaryWallet();
        var log = new LocalDiagnosticLog(Path.GetDirectoryName(files.DatabasePath)!);
        var results = await Task.WhenAll(Enumerable.Range(1, 16).Select(index =>
            Task.Run(() => log.TryWrite(DiagnosticEvent.SettingsWrite, reason: index), TestContext.Current.CancellationToken)));
        Assert.All(results, Assert.True);
        Assert.Equal(16, File.ReadAllLines(files.PathFor("cim.log")).Length);
    }

    [Fact]
    public void InaccessibleLogDirectoryReturnsFailureWithoutThrowing()
    {
        using var files = new TemporaryWallet();
        var invalidDirectory = files.PathFor("file.log");
        File.WriteAllText(invalidDirectory, "existing content");
        Assert.False(new LocalDiagnosticLog(invalidDirectory).TryWrite(DiagnosticEvent.Export, new IOException("synthetic")));
        Assert.Equal("existing content", File.ReadAllText(invalidDirectory));
    }

    [Fact]
    public void WalletBackupAndRestoreLogFailureWithoutMaskingExceptions()
    {
        using var files = new TemporaryWallet();
        var log = new LocalDiagnosticLog(Path.GetDirectoryName(files.DatabasePath)!);
        var wallet = new WalletDatabase(files.DatabasePath, log);
        wallet.InitializeNew();
        Assert.Throws<ArgumentException>(() => wallet.CreateBackup(wallet.DatabasePath));
        var missing = Assert.Throws<FileNotFoundException>(() => wallet.RestoreBackup(files.PathFor("private-source.db")));
        Assert.EndsWith("private-source.db", missing.FileName);
        var lines = File.ReadAllLines(files.PathFor("cim.log"));
        Assert.Equal(2, lines.Length);
        Assert.Contains("Backup", lines[0]);
        Assert.Contains("Restore", lines[1]);
        Assert.DoesNotContain("private-source", string.Join("", lines));
    }

    [Theory]
    [InlineData(5, OperationError.Busy)]
    [InlineData(6, OperationError.Busy)]
    [InlineData(8, OperationError.AccessDenied)]
    [InlineData(11, OperationError.InvalidData)]
    [InlineData(26, OperationError.InvalidData)]
    [InlineData(19, OperationError.Storage)]
    public void ErrorClassificationPreservesTheOriginalExceptionAndSqliteCause(int code, OperationError expected)
    {
        var sqlite = new SqliteException("synthetic", code);
        var failure = new DbUpdateException("synthetic", sqlite);
        var result = OperationFailure.FromException(failure);
        Assert.Equal(expected, result.Kind);
        Assert.Same(failure, result.Cause);
        Assert.Same(sqlite, result.Cause.InnerException);
    }

    [Fact]
    public void DistinguishesCancellationValidationIoAndUnexpectedFailures()
    {
        (Exception Error, OperationError Kind)[] cases =
        [
            (new OperationCanceledException(), OperationError.Cancelled),
            (new ArgumentOutOfRangeException(), OperationError.Validation),
            (new FileNotFoundException(), OperationError.MissingFile),
            (new IOException("outer", new UnauthorizedAccessException()), OperationError.AccessDenied),
            (new IOException(), OperationError.Io),
            (new DestinationExistsException(), OperationError.DestinationExists),
            (new InvalidOperationException(), OperationError.Unexpected)
        ];
        foreach (var (error, kind) in cases)
        {
            var result = OperationFailure.FromException(error);
            Assert.Equal(kind, result.Kind);
            Assert.Same(error, result.Cause);
        }
    }
}
