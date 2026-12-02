using System.Net;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Goals;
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

internal enum PositionWriteResult { Saved, Missing, Conflict, Unavailable, Failed, SavedReloadFailed }

internal sealed class MobileServices : IDisposable
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _local = new(1);
    private volatile ForegroundSession? _session;
    private PortfolioSnapshot? _latest;
    private CancellationTokenSource? _refresh;
    private long _publicationEpoch;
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
    public long PublicationEpoch => Interlocked.Read(ref _publicationEpoch);

    public async Task RunForegroundAsync(Action<LocalSettings> publishSettings, Action<PortfolioSnapshot?> publishPortfolio,
        CancellationToken token)
    {
        var session = new ForegroundSession(publishPortfolio, token);
        try
        {
            await _local.WaitAsync(token).ConfigureAwait(false);
            try
            {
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

                var local = Portfolio.Load();
                _session = session;
                SetLatest(session, local);
            }
            finally { _local.Release(); }

            if (Settings.Load().Settings.AutoRefreshEnabled && _latest is { } initial && NeedsRefresh(initial))
                await RefreshAsync().ConfigureAwait(false);

            var lastAutomatic = DateTimeOffset.UtcNow;
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
                var settings = Settings.Load().Settings;
                if (settings.AutoRefreshEnabled &&
                    DateTimeOffset.UtcNow - lastAutomatic >= TimeSpan.FromMinutes(settings.AutoRefreshMinutes))
                {
                    await RefreshAsync().ConfigureAwait(false);
                    lastAutomatic = DateTimeOffset.UtcNow;
                }
                else
                    await ReassessAsync(session).ConfigureAwait(false);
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
            if (_session is null)
                publishPortfolio(null);
        }
        finally { Interlocked.CompareExchange(ref _session, null, session); }
    }

    internal static bool NeedsRefresh(PortfolioSnapshot snapshot) => snapshot.Summary.Positions.Any(position =>
        snapshot.Market.ForSymbol(position.Symbol).Availability is QuoteAvailability.Stale or QuoteAvailability.Unavailable);

    public async Task<bool> RefreshAsync()
    {
        var session = _session;
        if (session is null || session.Token.IsCancellationRequested)
            return true;

        CancellationTokenSource cancellation;
        PortfolioSnapshot baseline;
        await _local.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.Token.IsCancellationRequested || _refresh is not null || _latest is not { } current ||
                current.Summary.Positions.Count == 0)
                return true;

            baseline = current;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            _refresh = cancellation;
        }
        finally { _local.Release(); }

        try
        {
            var result = await Portfolio.RefreshAsync(baseline, cancellation.Token).ConfigureAwait(false);
            await _local.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!cancellation.IsCancellationRequested && Portfolio.IsCurrent(result))
                    SetLatest(session, result);
            }
            finally { _local.Release(); }

            foreach (var failure in result.Market.Failures)
                Diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, failure.Cause, (int)failure.Error, (int?)failure.Status);
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return true; }
        catch (PortfolioSnapshotOutdatedException) { return true; }
        catch (Exception error)
        {
            Diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, error);
            return false;
        }
        finally
        {
            await _local.WaitAsync().ConfigureAwait(false);
            try
            {
                _refresh = null;
                cancellation.Dispose();
            }
            finally { _local.Release(); }
        }
    }

    public Task<PositionWriteResult> SavePositionAsync(Coin position, PortfolioSnapshot expected) =>
        WriteWalletAsync(() => position.Id == 0 ? Coins.InsertCoin(position, expected)
            : Coins.UpdateCoin(position.Id, position, expected), DiagnosticEvent.PositionWrite);

    public Task<PositionWriteResult> DeletePositionAsync(int id, PortfolioSnapshot expected) =>
        WriteWalletAsync(() => Coins.DeleteCoin(id, expected), DiagnosticEvent.PositionWrite);

    public Task<PositionWriteResult> SaveGoalAsync(Guid? id, GoalDraft draft) =>
        WriteWalletAsync(() => id is Guid goalId ? Goals.Update(goalId, draft) is not null
            : Goals.Create(draft) is not null, DiagnosticEvent.GoalWrite);

    public Task<PositionWriteResult> DeleteGoalAsync(Guid id) =>
        WriteWalletAsync(() => Goals.Delete(id), DiagnosticEvent.GoalWrite);

    public Task<PositionWriteResult> ReloadLocalAsync() =>
        WriteWalletAsync(static () => true, DiagnosticEvent.WalletRead);

    private async Task<PositionWriteResult> WriteWalletAsync(Func<bool> write, DiagnosticEvent operation)
    {
        var session = _session;
        if (session is null || session.Token.IsCancellationRequested)
            return PositionWriteResult.Unavailable;

        await _local.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.Token.IsCancellationRequested)
                return PositionWriteResult.Unavailable;

            var result = PositionWriteResult.Missing;
            try
            {
                if (write())
                    result = PositionWriteResult.Saved;
            }
            catch (Exception error)
            {
                var failure = OperationFailure.FromException(error);
                Diagnostics.TryWrite(operation, error, (int)failure.Kind);
                if (failure.Kind != OperationError.StaleSnapshot)
                    return PositionWriteResult.Failed;

                result = PositionWriteResult.Conflict;
            }

            Interlocked.Increment(ref _publicationEpoch);
            _refresh?.Cancel();
            try { SetLatest(session, Portfolio.Load()); }
            catch (Exception error)
            {
                Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
                SetLatest(session, null);
                if (result == PositionWriteResult.Saved)
                    return PositionWriteResult.SavedReloadFailed;
            }
            return result;
        }
        finally { _local.Release(); }
    }

    private async Task ReassessAsync(ForegroundSession session)
    {
        await _local.WaitAsync(session.Token).ConfigureAwait(false);
        try
        {
            if (_refresh is not null)
                return;

            var next = _latest is { } latest && Portfolio.IsCurrent(latest)
                ? Portfolio.Reassess(latest) : Portfolio.Load();
            if (!ReferenceEquals(next, _latest))
                SetLatest(session, next);
        }
        catch (Exception error) { Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error); }
        finally { _local.Release(); }
    }

    private void SetLatest(ForegroundSession session, PortfolioSnapshot? snapshot)
    {
        _latest = snapshot;
        if (!session.Token.IsCancellationRequested)
            session.Publish(snapshot);
    }

    public void Dispose() => _http.Dispose();

    private sealed record ForegroundSession(Action<PortfolioSnapshot?> Publish, CancellationToken Token);
}
