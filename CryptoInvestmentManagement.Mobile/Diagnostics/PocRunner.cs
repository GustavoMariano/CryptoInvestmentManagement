using System.Diagnostics;
using CryptoInvestmentManagement.Infra.Storage;

namespace CryptoInvestmentManagement.Mobile.Diagnostics;

internal enum PocStatus { Pass, Fail, NotRun }
internal sealed record PocCheck(string Name, PocStatus Status, string Detail, TimeSpan Elapsed);
internal sealed record PocRun(IReadOnlyList<PocCheck> Checks, PocPaths Paths, PocCharts? Charts);
internal sealed record PocCharts(IReadOnlyList<(string Name, decimal Value)> Allocation, IReadOnlyList<decimal?> History);

internal sealed class PocPaths
{
    public PocPaths(string root)
    {
        Root = Path.GetFullPath(root);
        foreach (var directory in new[] { "Data", "Backups", "Cache", "Settings", "Logs", "Staging" })
            Directory.CreateDirectory(Path.Combine(Root, directory));
    }

    public string Root { get; }
    public string Wallet => Path.Combine(Root, "Data", "CIM.db");
    public string Cache => Path.Combine(Root, "Cache", "market-binance-v1.db");
    public string Settings => Path.Combine(Root, "Settings", "settings.json");
    public string Logs => Path.Combine(Root, "Logs");
    public string Staging => Path.Combine(Root, "Staging");
    public string Backup => Path.Combine(Root, "Backups", "CIM-M002-Synthetic.db");
    public string Csv => Path.Combine(Staging, "CIM-M002-Synthetic.csv");
    public string Xlsx => Path.Combine(Staging, "CIM-M002-Synthetic.xlsx");
}

internal sealed class PocRunner(string runsRoot)
{
    public static readonly IReadOnlyList<string> CheckNames =
    [
        "SQLite native and wallet v5", "SQLite rollback, locks and atomic files", "EF Core CRUD and exact decimals",
        "Settings, concurrency and JSON log", "Binance Spot and offline cache", "Portfolio and seven simulators",
        "Nine goal types and history gaps", "XLSX and CSV", "WAL backup and SQLite v5 restore",
        "Binance import, manual quotes and portable v5 backup"
    ];

    public async Task<PocRun> ExecuteAsync(Action<PocCheck> report, CancellationToken token)
    {
        var paths = new PocPaths(Path.Combine(runsRoot, Guid.NewGuid().ToString("N")));
        using var scenario = new PocScenario(paths);
        var results = new List<PocCheck>();

        var native = await Check(0, true, () => Done(scenario.InitializeWallet()));
        await Check(1, native, () => Done(scenario.CheckStorage()));
        var ef = await Check(2, native, () => Done(scenario.CheckCrud()));
        var settings = await Check(3, true, () => Done(scenario.CheckPreferences()));
        var market = await Check(4, native, () => scenario.CheckMarketAsync(token));
        var portfolio = await Check(5, ef && market, () => Done(scenario.CheckPortfolio()));
        await Check(6, portfolio && settings, () => scenario.CheckGoalsAndHistoryAsync(token));
        await Check(7, portfolio, () => Done(scenario.CheckExports()));
        await Check(8, ef, () => Done(scenario.CheckBackup()));
        await Check(9, ef, () => scenario.CheckBinanceImportAsync(token));
        return new PocRun(results.AsReadOnly(), paths, scenario.Charts);

        async Task<bool> Check(int index, bool available, Func<Task<string>> action)
        {
            var clock = Stopwatch.StartNew();
            var status = PocStatus.NotRun;
            var detail = token.IsCancellationRequested ? "Canceled while leaving the foreground." : "A prerequisite did not pass.";
            if (available && !token.IsCancellationRequested)
            {
                try
                {
                    detail = await action().ConfigureAwait(false);
                    status = PocStatus.Pass;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    detail = "Canceled while leaving the foreground.";
                }
                catch (Exception error)
                {
                    status = PocStatus.Fail;
                    detail = Describe(error);
                }
            }
            var check = new PocCheck(CheckNames[index], status, detail, clock.Elapsed);
            results.Add(check);
            report(check);
            return status == PocStatus.Pass;
        }
    }

    public string CheckPreviousWallet()
    {
        if (!Directory.Exists(runsRoot))
            return "No previous synthetic run.";
        var previous = Directory.EnumerateDirectories(runsRoot)
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .Select(root => Path.Combine(root, "Data", "CIM.db"))
            .FirstOrDefault(File.Exists);
        if (previous is null)
            return "No previous synthetic wallet.";

        SQLitePCL.Batteries_V2.Init();
        new WalletDatabase(previous).ValidateCurrent();
        return "Previous synthetic wallet reopens with a valid schema.";
    }

    public static string Describe(Exception error)
    {
        var root = error.GetBaseException();
        return $"{root.GetType().Name}: {root.Message}";
    }

    private static Task<string> Done(string detail) => Task.FromResult(detail);
}
