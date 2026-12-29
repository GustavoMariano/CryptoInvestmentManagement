using System.IO;
using System.Net;
using System.Net.Http;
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

namespace CryptoInvestmentManagement.Desktop.Services;

public sealed class DesktopServices : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly HttpClient _http;
    private bool _disposed;

    public DesktopServices(string root, HttpMessageHandler? transport = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Choose an absolute local data directory.", nameof(root));
        root = Path.GetFullPath(root);

        Diagnostics = new LocalDiagnosticLog(Path.Combine(root, "Logs"));
        Wallet = new WalletDatabase(Path.Combine(root, "Data", "CIM.db"), Diagnostics);
        Coins = new CoinAppService(new CoinORM(Wallet));
        Settings = new LocalSettingsStore(Path.Combine(root, "Settings", "settings.json"));
        Cache = new MarketQuoteCache(Path.Combine(root, "Cache", "market-binance-v1.db"));
        Goals = new FinancialGoalService(new GoalStore(Wallet));
        History = new PortfolioHistoryService(new HistoryStore(Wallet), Settings, diagnostics: Diagnostics);
        Exporter = new PortfolioExporter();

        _http = new HttpClient(transport ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoInvestmentManagement/2.0");
        Market = new MarketQuoteService(_http, Cache);
        Portfolio = new PortfolioService(Coins, Market, History);
        Import = new ImportService(new WalletImportSnapshotReader(Wallet), Market);
        AssetQuotes = new AssetQuoteService(Wallet, Market);
        ShutdownToken = _shutdown.Token;
    }

    public static DesktopServices CreateProduction() => new(LocalPaths.Root);

    public LocalDiagnosticLog Diagnostics { get; }
    public WalletDatabase Wallet { get; }
    public CoinAppService Coins { get; }
    public LocalSettingsStore Settings { get; }
    public MarketQuoteCache Cache { get; }
    public MarketQuoteService Market { get; }
    public PortfolioService Portfolio { get; }
    public FinancialGoalService Goals { get; }
    public PortfolioHistoryService History { get; }
    public PortfolioExporter Exporter { get; }
    public ImportService Import { get; }
    public AssetQuoteService AssetQuotes { get; }
    public CancellationToken ShutdownToken { get; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _shutdown.Cancel();
        }
        finally
        {
            _http.Dispose();
            _shutdown.Dispose();
        }
    }
}
