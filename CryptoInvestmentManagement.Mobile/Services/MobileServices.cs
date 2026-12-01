using System.Net;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.Export;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed class MobileServices : IDisposable
{
    private readonly HttpClient _http;
    private bool _sqliteInitialized;

    public MobileServices(MobileStorage storage, HttpMessageHandler? transport = null)
    {
        Storage = storage;
        Diagnostics = new LocalDiagnosticLog(storage.Logs);
        Wallet = new WalletDatabase(storage.Wallet, Diagnostics);
        Coins = new CoinAppService(new CoinORM(Wallet));
        Settings = new LocalSettingsStore(storage.Settings);
        Quotes = new MarketQuoteCache(storage.Quotes);
        Goals = new FinancialGoalService(new GoalStore(Wallet));
        History = new PortfolioHistoryService(new HistoryStore(Wallet), Settings, diagnostics: Diagnostics);
        Exporter = new PortfolioExporter();
        _http = new HttpClient(transport ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoInvestmentManagement-Mobile/2.0");
        Market = new MarketQuoteService(_http, Quotes);
        Portfolio = new PortfolioService(Coins, Market, History);
    }

    public MobileStorage Storage { get; }
    public LocalDiagnosticLog Diagnostics { get; }
    public WalletDatabase Wallet { get; }
    public CoinAppService Coins { get; }
    public LocalSettingsStore Settings { get; }
    public MarketQuoteCache Quotes { get; }
    public FinancialGoalService Goals { get; }
    public PortfolioHistoryService History { get; }
    public PortfolioExporter Exporter { get; }
    public MarketQuoteService Market { get; }
    public PortfolioService Portfolio { get; }

    public async Task RunForegroundAsync(Action<LocalSettings> publishSettings, Action<PortfolioSnapshot?> publishPortfolio,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var settings = Settings.Load();
            if (settings.Cause is { } error)
                Diagnostics.TryWrite(DiagnosticEvent.SettingsRead, error);
            publishSettings(settings.Settings);

            if (!_sqliteInitialized)
            {
                SQLitePCL.Batteries_V2.Init();
                _sqliteInitialized = true;
            }

            if (Wallet.Exists)
                Wallet.ValidateOrUpgrade();
            else
                Wallet.InitializeNew();

            while (!token.IsCancellationRequested)
            {
                var snapshot = Portfolio.Load();
                PublishCurrent(snapshot, publishPortfolio, token);
                if (snapshot.Summary.Positions.Count == 0)
                    return;

                var currentSettings = Settings.Load().Settings;
                if (currentSettings.AutoRefreshEnabled && NeedsRefresh(snapshot))
                {
                    try
                    {
                        var refreshed = await Portfolio.RefreshAsync(snapshot, token).ConfigureAwait(false);
                        PublishCurrent(refreshed, publishPortfolio, token);
                    }
                    catch (PortfolioSnapshotOutdatedException)
                    {
                        token.ThrowIfCancellationRequested();
                    }
                }

                await Task.Delay(TimeSpan.FromMinutes(currentSettings.AutoRefreshMinutes), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested)
                return;
            Diagnostics.TryWrite(DiagnosticEvent.WalletStartup, error, (int)OperationFailure.FromException(error).Kind);
            publishPortfolio(null);
        }
    }

    internal static bool NeedsRefresh(PortfolioSnapshot snapshot) => snapshot.Summary.Positions.Any(position =>
        snapshot.Market.ForSymbol(position.Symbol).Availability is QuoteAvailability.Stale or QuoteAvailability.Unavailable);

    public void Dispose() => _http.Dispose();

    private void PublishCurrent(PortfolioSnapshot snapshot, Action<PortfolioSnapshot?> publish, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Portfolio.IsCurrent(snapshot))
            publish(snapshot);
    }
}
