using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.Export;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Data.Sqlite;
using SpreadsheetCell = DocumentFormat.OpenXml.Spreadsheet.Cell;

namespace CryptoInvestmentManagement.Mobile.Diagnostics;

internal sealed class PocScenario(PocPaths paths) : IDisposable
{
    public const decimal Exact = 0.1234567890123456789012345678m;
    public const string ExactText = "0.1234567890123456789012345678";
    private static readonly string[] Symbols = ["BTC", "ETH"];
    private static readonly MarketQuoteOptions SyntheticOptions = new() { RequestSpacing = TimeSpan.Zero, MaxRetryDelay = TimeSpan.Zero };
    private readonly PocClock _clock = new();
    private readonly SyntheticMarket _transport = new();
    private readonly WalletDatabase _wallet = new(paths.Wallet, new LocalDiagnosticLog(paths.Logs));
    private readonly LocalSettingsStore _settings = new(paths.Settings);
    private HttpClient? _http;
    private PortfolioService? _portfolio;
    private PortfolioSnapshot? _complete;
    public PocCharts? Charts { get; private set; }

    public string InitializeWallet()
    {
        SQLitePCL.Batteries_V2.Init();
        _wallet.InitializeNew();
        _wallet.ValidateOrUpgrade();
        using var database = Open(paths.Wallet);
        Require((long?)Scalar(database, "PRAGMA user_version") == 5, "The wallet schema is not v5.");
        Require(Equals(Scalar(database, "PRAGMA integrity_check"), "ok"), "SQLite integrity check failed.");
        return $"SQLite {Scalar(database, "SELECT sqlite_version()")} · SQLitePCLRaw {SQLitePCL.raw.GetNativeLibraryName()}";
    }

    public async Task<string> CheckBinanceImportAsync(CancellationToken token)
    {
        var wallet = new WalletDatabase(Path.Combine(paths.Staging, "binance-synthetic.db"));
        wallet.InitializeNew();
        using var network = new HttpClient(new SyntheticMarket());
        var quotes = new MarketQuoteService(network, new MarketQuoteCache(Path.Combine(paths.Staging, "import-cache.db")));
        var importer = new ImportService(new WalletImportSnapshotReader(wallet), quotes);
        var start = new DateTimeOffset(2048, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var proof = new LocalImportEvidence("synthetic");
        var evidence = new PositionReconstructionEvidence(
            new Dictionary<InventoryKey, InventoryCoverage> { [new("Spot", "SYN")] = new(proof, ZeroFromInception: proof) },
            new Dictionary<int, HistoricalOperationEvidence> { [2] = new(new(12.5m, proof)) });
        using var csv = new ImportDiagnosticStream(Encoding.UTF8.GetBytes(
            "User ID,Time,Account,Operation,Coin,Change,Remark\nsynthetic,2048-01-01 10:00:00,Spot,Deposit,SYN,2,"));
        var prepared = await importer.PrepareAsync(csv, new(TimeZoneInfo.Utc, start, start.AddDays(1), BinanceCsvCoverage.Partial),
            evidence, cancellationToken: token);
        var choices = new Dictionary<string, ImportAssetSelection> { ["SYN"] = new() };
        var plan = importer.Preview(prepared, choices, token);
        var approval = importer.Confirm(plan, new(plan.Id, true, []), evidence, cancellationToken: token).Approval
            ?? throw new InvalidOperationException("Synthetic import approval failed.");
        var applied = importer.Apply(approval, evidence, cancellationToken: token);
        Require(applied.Status == ImportCommitStatus.Applied && applied.Portfolio?.HistoryRecording is null,
            "Atomic synthetic import or local refresh failed.");
        Require(importer.Preview(prepared, choices, token).Assets.Single().Issues.HasFlag(ImportPlanIssue.AlreadyImported),
            "Duplicate import was not blocked.");
        int id = applied.Batch!.Assets.Single().SurvivingId!.Value;
        var manual = new ManualUsdQuote(7.125m, start, "synthetic device");
        new AssetQuoteService(wallet, quotes).SetManual("SYN", manual, [id]);
        var backup = Path.Combine(paths.Root, "Backups", "CIM-IMP007-Exchange.db");
        wallet.CreateBackup(backup);
        var restored = new WalletDatabase(Path.Combine(paths.Staging, "restored-binance.db"));
        restored.RestoreBackupToNewWallet(backup);
        var snapshot = new WalletImportSnapshotReader(restored).Read(token);
        Require(snapshot.Positions.Single().Quantity == 2m && snapshot.QuoteSettings.Single().ManualQuote == manual &&
            snapshot.Batches.Single().Id == applied.Batch.Id, "Portable v5 backup lost import data.");
        return "Non-seekable import, deduplication, manual quote and v5 backup/restore verified.";
    }

    private sealed class ImportDiagnosticStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    public string CheckStorage()
    {
        using var database = Open(paths.Wallet);
        using (var transaction = database.BeginTransaction())
        {
            InsertRaw(database, transaction, "ROLLBACK");
            transaction.Rollback();
        }
        Require((long?)Scalar(database, "SELECT COUNT(*) FROM TB_CRYPTO_COINS") == 0, "Rollback left a position.");

        using (File.Open(paths.Wallet + ".cim-lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Expect<IOException>(_wallet.ValidateCurrent);
        new WalletDatabase(paths.Wallet).ValidateCurrent();

        var path = Path.Combine(paths.Staging, "atomic.txt");
        AtomicFile.Write(path, stream => stream.Write("before"u8));
        Expect<InvalidOperationException>(() => AtomicFile.Write(path, stream =>
        {
            stream.Write("interrupted"u8);
            throw new InvalidOperationException("Synthetic interruption.");
        }, overwrite: true));
        Require(File.ReadAllText(path) == "before", "Failed promotion lost the previous file.");
        AtomicFile.Write(path, stream => stream.Write("after"u8), overwrite: true);
        Require(File.ReadAllText(path) == "after" && !Directory.EnumerateFiles(paths.Staging, "*.partial").Any(),
            "Atomic replacement left unexpected content.");
        return "Rollback, lock exclusion, re-open and staging promotion passed.";
    }

    public string CheckCrud()
    {
        var orm = new CoinORM(_wallet);
        var coins = new CoinAppService(orm);
        var empty = orm.ReadPositions();
        var exact = new Coin(0, "BTC", Exact, Exact, 0m);
        Require(coins.InsertCoin(exact) && exact.Id > 0, "EF insert did not generate an ID.");
        var created = orm.ReadPositions();
        Require(!orm.IsCurrent(empty.Revision) && orm.IsCurrent(created.Revision), "Insert did not advance the revision.");
        Require(created.Positions.Single().Quantity == Exact && coins.GetCoinById(exact.Id)?.AmountInvested == Exact,
            "EF did not read the exact decimal.");
        using (var database = Open(paths.Wallet))
        {
            Require(Equals(Scalar(database, "SELECT Quantity FROM TB_CRYPTO_COINS"), ExactText) &&
                Equals(Scalar(database, "SELECT typeof(AmountInvested) FROM TB_CRYPTO_COINS"), "text") &&
                Equals(Scalar(database, "SELECT AmountInvested FROM TB_CRYPTO_COINS"), ExactText),
                "The persisted quantity and capital must be canonical TEXT.");
        }

        var edited = new Coin(0, "BTC", Exact, 1m, 0m);
        Require(orm.Update(exact.Id, edited, created.Revision), "EF update failed.");
        var reopened = new CoinORM(new WalletDatabase(paths.Wallet));
        var afterEdit = reopened.ReadPositions();
        var row = reopened.GetById(exact.Id);
        Require(row is { AmountInvested: 1m, Quantity: Exact } && row.Id == exact.Id &&
            !reopened.IsCurrent(created.Revision), "EF update did not preserve identity and advance the revision.");
        Require(reopened.Delete(exact.Id, afterEdit.Revision) && reopened.GetById(exact.Id) is null &&
            !reopened.IsCurrent(afterEdit.Revision), "EF delete did not advance the revision.");
        var btc = new Coin(0, "BTC", 2m, 50m, 0m);
        Require(coins.InsertCoin(btc) && btc.Id > exact.Id, "SQLite recycled a deleted position ID.");
        Require(coins.InsertCoin(new Coin(0, "ETH", 3m, 100m, 0m)), "Second position failed.");
        return $"EF model, SaveChanges, queries, update, delete and re-open passed. Exact TEXT: {ExactText}.";
    }

    public string CheckPreferences()
    {
        File.WriteAllText(paths.Settings, """{"version":1,"autoRefreshEnabled":true,"autoRefreshMinutes":5}""");
        Require(_settings.Load().State == SettingsLoadState.Loaded, "Version 1 preferences did not load.");
        Parallel.Invoke(
            () => _settings.Update(value => value with { AutoRefreshMinutes = 15 }),
            () => new LocalSettingsStore(paths.Settings).Update(value => value with
            {
                PortfolioHistoryEnabled = true, Language = LocalSettings.BrazilianPortugueseLanguage
            }));
        var loaded = _settings.Load();
        Require(loaded.Settings is { PortfolioHistoryEnabled: true, AutoRefreshMinutes: 15, Language: "pt-BR" },
            "Concurrent preference updates were lost.");
        using var settingsJson = JsonDocument.Parse(File.ReadAllBytes(paths.Settings));
        Require(settingsJson.RootElement.EnumerateObject().Select(property => property.Name).SequenceEqual(
            ["version", "autoRefreshEnabled", "autoRefreshMinutes", "portfolioHistoryEnabled", "theme", "language", "isSidebarExpanded"]),
            "The settings JSON contract changed.");

        var log = new LocalDiagnosticLog(paths.Logs, _clock);
        Require(log.TryWrite(DiagnosticEvent.SettingsWrite, new IOException("synthetic private value")), "Local diagnostic write failed.");
        var text = File.ReadAllText(Path.Combine(paths.Logs, "cim.log"));
        using var entry = JsonDocument.Parse(text);
        var json = entry.RootElement;
        Require(json.GetProperty("operation").GetString() == "SettingsWrite" &&
            json.GetProperty("reason").ValueKind == JsonValueKind.Null &&
            json.GetProperty("httpStatus").ValueKind == JsonValueKind.Null &&
            json.GetProperty("atUtc").GetDateTimeOffset() == PocClock.Initial &&
            json.GetProperty("causes")[0].GetProperty("Type").GetString() == nameof(IOException) &&
            json.GetProperty("causes")[0].GetProperty("Code").GetInt32() != 0 &&
            !text.Contains("synthetic private value", StringComparison.Ordinal), "The diagnostic JSON contract changed.");
        return $"Settings v1 and JSON log passed. Default JSON reflection: {JsonSerializer.IsReflectionEnabledByDefault}.";
    }

    public async Task<string> CheckMarketAsync(CancellationToken token)
    {
        _http = new HttpClient(_transport);
        var market = new MarketQuoteService(_http, new MarketQuoteCache(paths.Cache), SyntheticOptions, _clock);
        var result = await market.RefreshAsync(Symbols, token).ConfigureAwait(false);
        Require(result.UpdateState == MarketUpdateState.Updated && result.ForSymbol("BTC").Price?.Price == 40m &&
            result.ForSymbol("ETH").Price?.Price == 37.5m && _transport.Requests == 2, "Direct USD or explicit USDT conversion failed.");

        _transport.Scenario = MarketScenario.Invalid;
        var invalid = await market.RefreshAsync(Symbols, token).ConfigureAwait(false);
        Require(invalid.ForSymbol("BTC").Error == MarketError.InvalidPrice, "A numeric JSON price was accepted.");
        _transport.Scenario = MarketScenario.RateLimited;
        var limited = await market.RefreshAsync(Symbols, token).ConfigureAwait(false);
        Require(limited.Failures.Any(failure => failure.Error == MarketError.RateLimited &&
            failure.Status == HttpStatusCode.TooManyRequests && failure.RetryAtUtc > _clock.UtcNow), "HTTP 429 did not defer refresh.");
        _clock.UtcNow = _clock.UtcNow.AddMinutes(1);

        _transport.Scenario = MarketScenario.Offline;
        var reopened = new MarketQuoteService(_http, new MarketQuoteCache(paths.Cache), SyntheticOptions, _clock);
        var offline = await reopened.RefreshAsync(Symbols, token).ConfigureAwait(false);
        Require(offline.Failures.Any(failure => failure.Error == MarketError.Connection) &&
            offline.ForSymbol("ETH") is { Availability: QuoteAvailability.Cached, Price.Price: 37.5m },
            "The re-opened market cache did not preserve the last quote offline.");

        _transport.Scenario = MarketScenario.Paused;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = market.RefreshAsync(Symbols, cancellation.Token);
        try
        {
            await _transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4), token).ConfigureAwait(false);
            var concurrent = await market.RefreshAsync(Symbols, token).ConfigureAwait(false);
            Require(concurrent.UpdateState == MarketUpdateState.Busy, "A second simultaneous refresh was allowed.");
        }
        finally
        {
            await cancellation.CancelAsync().ConfigureAwait(false);
            try { await pending.ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        Require(pending.IsCanceled, "The synthetic HTTP request did not cancel.");
        _transport.Scenario = MarketScenario.Valid;
        _portfolio = new PortfolioService(new CoinAppService(new CoinORM(_wallet)), reopened);
        return "exchangeInfo, ticker, USD/USDT, invalid price, 429, offline cache, cancel and single refresh passed.";
    }

    public string CheckPortfolio()
    {
        _complete = _portfolio!.Load();
        Require(_complete.Summary is { TotalInvested: 150m, CurrentValue: 192.5m, TotalProfit: 42.5m, ValuedPositionCount: 2 },
            "The consolidated portfolio did not match the reference fixture.");
        var coins = new CoinAppService(new CoinORM(_wallet));
        var unquoted = new Coin(0, "M002UNQUOTED", 1m, 2m, 0m);
        coins.InsertCoin(unquoted);
        Require(_portfolio.Load().Summary is { CurrentValue: null, ValuedSubtotal: 192.5m, ValuedPositionCount: 2 },
            "A partially valued wallet exposed an integral total.");
        Require(coins.DeleteCoin(unquoted.Id), "Synthetic partial position did not delete.");
        _complete = _portfolio.Load();

        var position = new PositionAmounts(2m, 50m);
        Require(ContributionSimulator.AfterPurchase(position, 10m, 10m).Value?.FinalQuantity == 3m,
            "Contribution simulation differs from the reference fixture.");
        Require(ContributionSimulator.ForTargetAverage(position, 10m, 20m).Value?.RequiredContributionUsd == 10m,
            "Target average simulation differs from the reference fixture.");
        Require(PositionSimulator.FutureValue(position, 40m).Value?.FutureValueUsd == 80m &&
            PositionSimulator.QuoteForProfit(position, 30m).Value?.RequiredPriceUsd == 40m &&
            PositionSimulator.QuoteForReturn(position, 60m).Value?.RequiredPriceUsd == 40m,
            "Future value or profit target differs from the reference fixture.");
        Require(SaleSimulator.ByQuantity(position, 40m, 1m).Value?.RealizedProfitUsd == 15m &&
            SaleSimulator.ByPercentage(position, 40m, 50m).Value?.SoldQuantity == 1m &&
            PositionSimulator.BreakEven(position).Value?.BreakEvenPriceUsd == 25m,
            "Partial sale or break-even differs from the reference fixture.");
        Require(PortfolioSimulator.WithGeneralChange(_complete.GetSimulationPositions(), 0m).Value?.Projected.ValueUsd == 192.5m,
            "Portfolio projection differs from the reference fixture.");
        return "Full USD 192.5, partial subtotal USD 192.5 and seven simulator tools passed.";
    }

    public async Task<string> CheckGoalsAndHistoryAsync(CancellationToken token)
    {
        var snapshot = _complete!;
        var position = snapshot.Summary.Positions.First();
        var service = new FinancialGoalService(new GoalStore(_wallet, _clock));
        var expected = new decimal[] { 192.5m, 42.5m, 28.333333333333333333333333333m, 2m, 25m, 40m, 80m, 30m, 60m };
        foreach (var type in Enum.GetValues<GoalType>())
        {
            var draft = new GoalDraft(type, 1m, Name: $"CIM M002 {type}");
            service.Create(draft with
            {
                AssetSymbol = draft.Scope == GoalScope.Asset ? "BTC" : null,
                PositionId = draft.Scope == GoalScope.Position ? position.Id : null
            });
        }
        var evaluated = FinancialGoalService.Evaluate(service.GetAll(), snapshot)
            .OrderBy(goal => goal.Goal.Definition.Type).Select(goal => goal.Current);
        Require(evaluated.SequenceEqual(expected.Select(static value => (decimal?)value)), "One or more goal types differ from the reference fixture.");

        var history = new PortfolioHistoryService(new HistoryStore(_wallet), _settings, _clock);
        var market = new MarketQuoteService(_http!, new MarketQuoteCache(paths.Cache), SyntheticOptions, _clock);
        var historicalPortfolio = new PortfolioService(new CoinAppService(new CoinORM(_wallet)), market, history);
        historicalPortfolio.Load();
        _clock.UtcNow = _clock.UtcNow.AddDays(1);
        _clock.Zone = TimeZoneInfo.CreateCustomTimeZone("CIM-M002-Offset", TimeSpan.FromHours(2), "CIM M002", "CIM M002");
        _complete = await historicalPortfolio.RefreshAsync(historicalPortfolio.Load(), token).ConfigureAwait(false);
        _clock.UtcNow = _clock.UtcNow.AddDays(1);
        _complete = await historicalPortfolio.RefreshAsync(historicalPortfolio.Load(), token).ConfigureAwait(false);
        var points = history.GetSeries();
        Require(points.Count == 3 && points[0].ReferenceDate == new DateOnly(2025, 1, 1) &&
            points[1].ReferenceDate == new DateOnly(2025, 1, 3) && points[0].LocalOffsetMinutes == 0 &&
            points[1].LocalOffsetMinutes == 120 && points[2].ReferenceDate == new DateOnly(2025, 1, 4) &&
            history.GetDetails(points[2].Id)?.Positions.Count == 2,
            "Recorded civil dates, UTC offset or history details did not match.");
        var allocations = PortfolioAllocation.Divide(_complete.Summary.Positions.Select(item =>
            new PortfolioAllocationInput(item.Symbol!, item.Symbol!, item.CurrentValue!.Value)), _complete.Summary.CurrentValue);
        Charts = new PocCharts(allocations.Select(item => (item.Symbol, item.Value)).ToArray(),
            [points[0].ValueUsd, null, points[1].ValueUsd, points[2].ValueUsd]);
        return "Nine goal evaluations, three history points, one missing civil day and changed offset passed.";
    }

    public string CheckExports()
    {
        var coins = new CoinAppService(new CoinORM(_wallet));
        var row = new Coin(0, "=1+1", Exact, Exact, 0m);
        coins.InsertCoin(row);
        try
        {
            var snapshot = _portfolio!.Load();
            var exporter = new PortfolioExporter();
            exporter.Export(paths.Csv, snapshot);
            exporter.Export(paths.Xlsx, snapshot);

            var bytes = File.ReadAllBytes(paths.Csv);
            var text = File.ReadAllText(paths.Csv, Encoding.UTF8);
            Require(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) &&
                text.Contains("TOTAL", StringComparison.Ordinal) &&
                text.Contains(ExactText, StringComparison.Ordinal) &&
                text.Contains("\"'=1+1\"", StringComparison.Ordinal) &&
                text.Contains("2025-01-", StringComparison.Ordinal), "CSV metadata, data, precision or formula guard differs.");
            using var document = SpreadsheetDocument.Open(paths.Xlsx, isEditable: false);
            var cells = document.WorkbookPart!.WorksheetParts
                .SelectMany(part => part.Worksheet?.Descendants<SpreadsheetCell>() ?? []).ToArray();
            Require(cells.Any(cell => cell.InnerText == ExactText && cell.DataType?.Value == CellValues.InlineString) &&
                cells.Any(cell => cell.InnerText == "=1+1" && cell.DataType?.Value == CellValues.InlineString) &&
                cells.Any(cell => cell.StyleIndex?.Value == 4 && double.TryParse(cell.InnerText,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out _)) &&
                cells.Any(cell => cell.InnerText == "Symbol") && cells.All(cell => cell.CellFormula is null),
                "XLSX metadata, date, precision or formula guard differs.");
        }
        finally
        {
            coins.DeleteCoin(row.Id);
        }
        return "CSV BOM/UTC/formula guard and XLSX text precision/date/round-trip passed.";
    }

    public string CheckBackup()
    {
        using var database = Open(paths.Wallet);
        Require(Equals(Scalar(database, "PRAGMA journal_mode=WAL"), "wal"), "Could not enable WAL for the fixture.");
        Scalar(database, "PRAGMA wal_autocheckpoint=0");
        using (var transaction = database.BeginTransaction())
        {
            InsertRaw(database, transaction, "M002WAL");
            transaction.Commit();
        }
        Require(new FileInfo(paths.Wallet + "-wal").Length > 32, "The committed WAL did not contain a page.");
        _wallet.CreateBackup(paths.Backup);
        var snapshot = ReadWallet(paths.Wallet);
        Require(!File.Exists(paths.Backup + "-wal") && !File.Exists(paths.Backup + "-shm") &&
            ReadWallet(paths.Backup).SequenceEqual(snapshot), "Backup was not standalone or differs from the source.");

        var restored = Path.Combine(paths.Staging, "restored.db");
        RestoreFixture(paths.Backup, restored);
        var digest = SHA256.HashData(File.ReadAllBytes(restored));
        var invalid = Path.Combine(paths.Staging, "invalid.db");
        File.WriteAllText(invalid, "Synthetic invalid backup");
        Expect<Exception>(() => new WalletDatabase(restored).RestoreBackup(invalid),
            error => error is SqliteException or InvalidDataException);
        Require(digest.SequenceEqual(SHA256.HashData(File.ReadAllBytes(restored))) && ReadWallet(restored).SequenceEqual(snapshot),
            "Invalid restore changed the previous wallet.");
        return "Committed WAL copied into a standalone backup. Schema, IDs, sequence, exact values, goals and history matched.";
    }

    public static void RestoreFixture(string source, string destination)
    {
        var wallet = new WalletDatabase(destination);
        wallet.ValidateBackup(source);
        using (var connection = Open(source, SqliteOpenMode.ReadOnly))
        {
            Require((long?)Scalar(connection, "SELECT count(*) FROM TB_CRYPTO_COINS " +
                "WHERE Symbol='M002WAL' AND Quantity='0.1234567890123456789012345678'") == 1,
                "Choose a synthetic backup produced by the M002 fixture.");
        }
        var expected = ReadWallet(source);
        wallet.RestoreBackup(source);
        wallet.ValidateCurrent();
        Require(ReadWallet(destination).SequenceEqual(expected), "Transferred data does not match the source fixture.");
    }

    public static async Task<string> CheckPublicMarketAsync(string staging, CancellationToken token)
    {
        SQLitePCL.Batteries_V2.Init();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var cache = new MarketQuoteCache(Path.Combine(staging, $"public-market-{Guid.NewGuid():N}.db"));
        var report = await new MarketQuoteService(http, cache).RefreshAsync(Symbols, token).ConfigureAwait(false);
        if (report.Failures.FirstOrDefault() is { } error)
            throw new InvalidOperationException($"Public Binance request: {error.Error}, HTTP {(int?)error.Status}.");
        return $"Public catalog/ticker reachable. Sample quote states: {string.Join(", ", Symbols.Select(symbol => $"{symbol} {report.ForSymbol(symbol).DisplayState}"))}.";
    }

    public void Dispose()
    {
        _http?.Dispose();
        _transport.Dispose();
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWrite)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void InsertRaw(SqliteConnection connection, SqliteTransaction transaction, string symbol)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO TB_CRYPTO_COINS (Symbol, Quantity, AmountInvested, TargetProfitPrice)
            VALUES ($symbol, $exact, $exact, '0');
            """;
        command.Parameters.AddWithValue("$symbol", symbol);
        command.Parameters.AddWithValue("$exact", ExactText);
        command.ExecuteNonQuery();
    }

    private static string[] ReadWallet(string path)
    {
        using var database = Open(path, SqliteOpenMode.ReadOnly);
        Require((long?)Scalar(database, "PRAGMA user_version") == 5 &&
            Equals(Scalar(database, "PRAGMA integrity_check"), "ok"), "Wallet integrity or version differs.");
        var rows = new List<string>();
        foreach (var table in new[] { "TB_CRYPTO_COINS", "sqlite_sequence", "TB_FINANCIAL_GOALS",
                     "TB_PORTFOLIO_HISTORY", "TB_PORTFOLIO_HISTORY_POSITIONS" })
        {
            using var command = database.CreateCommand();
            command.CommandText = $"SELECT * FROM {table}";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add(table + "|" + string.Join('|', Enumerable.Range(0, reader.FieldCount)
                    .Select(index => reader.IsDBNull(index) ? "<null>" : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture))));
        }
        rows.Sort(StringComparer.Ordinal);
        return rows.ToArray();
    }

    private static void Expect<T>(Action action, Func<T, bool>? match = null) where T : Exception
    {
        try { action(); }
        catch (T error) when (match?.Invoke(error) != false) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
