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
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.Services;

internal enum PositionWriteResult { Saved, Missing, Conflict, Unavailable, Failed, SavedReloadFailed }

internal sealed partial class MobileServices : IDisposable
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _local = new(1);
    private readonly SemaphoreSlim _exclusive = new(1);
    private readonly SemaphoreSlim _scheduleChanged = new(0, 1);
    private readonly Action<MobileStorage> _prepareStorage;
    private volatile ForegroundSession? _session;
    private PortfolioSnapshot? _latest;
    private CancellationTokenSource? _refresh;
    private TaskCompletionSource? _refreshFinished;
    private bool _automaticRefresh;
    private bool _maintenance;
    private DateTimeOffset? _lastAutomatic;
    private long _publicationEpoch;
    private bool _sqliteInitialized;
    private bool _loadImportLocally;

    public MobileServices(MobileStorage storage, HttpMessageHandler? transport = null, Action<MobileStorage>? prepareStorage = null)
    {
        Storage = storage;
        DataFiles = new MobileDataFiles(storage);
        _prepareStorage = prepareStorage ?? (value => Directory.CreateDirectory(value.Root));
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
        Import = new ImportService(new WalletImportSnapshotReader(Wallet), Market);
        AssetQuotes = new AssetQuoteService(Wallet, Market);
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
    public ImportService Import { get; }
    public AssetQuoteService AssetQuotes { get; }
    internal CancellationToken ImportForeground => _session?.Token ?? new CancellationToken(canceled: true);
    public long PublicationEpoch => Interlocked.Read(ref _publicationEpoch);

    public async Task RunForegroundAsync(Action<LocalSettings> publishSettings, Action<PortfolioSnapshot?> publishPortfolio,
        CancellationToken token)
    {
        var session = new ForegroundSession(publishPortfolio, publishSettings, token);
        try
        {
            await ReadLocalAsync(() =>
            {
                _prepareStorage(Storage);
                TryFinishErasure();
                TryPruneTransfers();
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

                var local = Portfolio.Load(recordHistory: !_loadImportLocally);
                token.ThrowIfCancellationRequested();
                _loadImportLocally = false;
                _session = session;
                SignalImportForeground(token);
                SetLatest(session, local);
                return true;
            }, token).ConfigureAwait(false);

            while (!token.IsCancellationRequested)
            {
                await ReassessAsync(session).ConfigureAwait(false);
                var automatic = await ReadLocalAsync(() => AutomaticRefreshDue(Settings.Load().Settings,
                    _latest, _lastAutomatic, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
                if (automatic)
                {
                    _lastAutomatic = DateTimeOffset.UtcNow;
                    await RefreshAsync(automatic: true).ConfigureAwait(false);
                }
                await _scheduleChanged.WaitAsync(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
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
        snapshot.Market.CanUseApiFeatures(position.Symbol) &&
        snapshot.Market.ForSymbol(position.Symbol).Availability is QuoteAvailability.Stale or QuoteAvailability.Unavailable);

    internal static bool AutomaticRefreshDue(LocalSettings settings, PortfolioSnapshot? snapshot,
        DateTimeOffset? lastAttempt, DateTimeOffset now) =>
        settings.AutoRefreshEnabled && snapshot is not null && NeedsRefresh(snapshot) &&
        (lastAttempt is null || now - lastAttempt >= TimeSpan.FromMinutes(settings.AutoRefreshMinutes));

    public Task<bool> RefreshAsync() => RefreshAsync(automatic: false);

    private async Task<bool> RefreshAsync(bool automatic, bool recordHistory = true, CancellationToken caller = default)
    {
        var session = _session;
        if (session is null || session.Token.IsCancellationRequested)
            return true;

        CancellationTokenSource cancellation;
        PortfolioSnapshot baseline;
        await _local.WaitAsync().ConfigureAwait(false);
        try
        {
            if (session.Token.IsCancellationRequested || _maintenance || _refresh is not null || _latest is not { } current ||
                current.Summary.Positions.Count == 0 || (automatic && !Settings.Load().Settings.AutoRefreshEnabled))
                return true;

            baseline = current;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(session.Token, caller);
            _refresh = cancellation;
            _refreshFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _automaticRefresh = automatic;
        }
        finally { _local.Release(); }

        try
        {
            var result = await Portfolio.RefreshAsync(baseline, cancellation.Token, recordHistory).ConfigureAwait(false);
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
                _automaticRefresh = false;
                cancellation.Dispose();
                _refreshFinished?.TrySetResult();
                _refreshFinished = null;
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
            if (session.Token.IsCancellationRequested || _maintenance)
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
            if (_refresh is not null || _maintenance)
                return;

            var next = _latest is { } latest && Portfolio.IsCurrent(latest)
                ? Portfolio.Reassess(latest) : Portfolio.Load(recordHistory: !_loadImportLocally);
            _loadImportLocally = false;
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

    private sealed record ForegroundSession(Action<PortfolioSnapshot?> Publish, Action<LocalSettings> PublishSettings,
        CancellationToken Token);
}
