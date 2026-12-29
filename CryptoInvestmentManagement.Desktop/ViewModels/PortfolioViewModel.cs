using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class PortfolioViewModel : ObservableObject, IDisposable
{
    private readonly DesktopServices _services;
    private readonly LocalizationSource _localization;
    private readonly IPortfolioDialogs _dialogs;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _stop;
    private PortfolioSnapshot? _snapshot;
    private LocalSettings _preferences = new();
    private IReadOnlyList<PortfolioRow> _rows = [];
    private IReadOnlyList<PortfolioSlice> _distribution = [];
    private PortfolioRow? _selectedPosition;
    private string? _noticeKey;
    private OperationError? _operationError;
    private bool _initialized;
    private bool _isLoading = true;
    private bool _isRefreshing;
    private bool _isOperationBusy;
    private bool _refreshFailed;
    private bool _disposed;
    private int _generation;
    private int _noticeVersion;

    public PortfolioViewModel(DesktopServices services, LocalizationSource localization, IPortfolioDialogs dialogs,
        TimeProvider? clock = null)
    {
        _services = services;
        _localization = localization;
        _dialogs = dialogs;
        _clock = clock ?? TimeProvider.System;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(services.ShutdownToken);
        _stop = _lifetime.Token;
        _localization.PropertyChanged += OnLanguageChanged;
    }

    public IReadOnlyList<PortfolioRow> Rows => _rows;
    public PortfolioSnapshot? Snapshot => _snapshot;
    public bool UserExpandedDistribution { get; set; } = true;
    internal DesktopServices Services => _services;
    public IReadOnlyList<PortfolioSlice> Distribution => _distribution;
    public PortfolioRow? SelectedPosition
    {
        get => _selectedPosition;
        set
        {
            if (SetProperty(ref _selectedPosition, value))
                UpdateCommands();
        }
    }

    public decimal? TotalInvested => _snapshot?.Summary.Consolidated.Invested;
    public decimal? PortfolioValue => _snapshot?.Summary.Consolidated.Value;
    public decimal? TotalProfit => _snapshot?.Summary.Consolidated.Profit;
    public decimal? TotalReturn => _snapshot?.Summary.Consolidated.Return;
    public string FinancialCoverage => _snapshot?.Summary is { Positions.Count: > 0 } s &&
        (s.Consolidated.MatchedCount < s.Positions.Count || s.Consolidated.HasEstimatedCost)
        ? string.Format(_localization.Culture, _localization["PortfolioFinancialCoverage"],
            s.Consolidated.CostCount, s.ValuedPositionCount, s.Consolidated.MatchedCount, s.Positions.Count) +
            (s.Consolidated.HasEstimatedCost ? " · " + _localization["PortfolioFinancialEstimated"] : "") +
            (s.Consolidated.Invested is > 0m && s.Consolidated.CostCount < s.Positions.Count
                ? " · " + _localization["PortfolioInvestedWeightPartial"] : "") : "";
    public decimal? DistributionTotal => PortfolioValue ?? _snapshot?.Summary.ValuedSubtotal;
    public bool HasPositions => Rows.Count > 0;
    public bool HasDistribution => Distribution.Count > 0;
    public bool IsEmpty => _snapshot is not null && !HasPositions;
    public bool IsPartial => _snapshot?.Summary is { } summary && summary.ValuedPositionCount > 0 && summary.ValuedPositionCount < Rows.Count;
    public bool IsStale => _snapshot?.HasStalePrices == true;
    public bool IsLoading => _isLoading;
    public bool IsRefreshing => _isRefreshing;
    public bool IsOperationBusy => _isOperationBusy;
    public bool IsOperationError => _operationError.HasValue;
    public bool HasOperationNotice => OperationNotice is not null;
    public string? OperationNotice => _operationError is OperationError error ? _localization.Describe(error)
        : _noticeKey is { } key ? _localization[key] : null;

    public string StatusText
    {
        get
        {
            var items = new List<string>(5) { _localization["BinanceSpot"] };
            if (IsLoading)
            {
                items.Add(_localization["PortfolioLoading"]);
                return string.Join(" · ", items);
            }

            if (IsRefreshing)
                items.Add(_localization["PortfolioMarketRefreshing"]);
            else if (_refreshFailed || _snapshot?.Market.UpdateState == MarketUpdateState.Failed)
                items.Add(_localization["PortfolioMarketFailed"]);
            else if (_snapshot?.Market.UpdateState == MarketUpdateState.Partial)
                items.Add(_localization["PortfolioMarketPartial"]);
            else if (_snapshot?.Market.UpdateState == MarketUpdateState.Updated && !IsStale)
                items.Add(_localization["PortfolioMarketFresh"]);
            else if (!Rows.Any(UsesStoredQuote) && !Rows.Any(row => row.IsManualOnly))
                items.Add(_localization[HasPositions ? "PortfolioMarketUnavailable" : "StatusReady"]);

            if (Rows.Any(UsesStoredQuote))
                items.Add(_localization["PortfolioMarketCached"]);
            if (Rows.Count > 0 && Rows.All(row => row.IsManualOnly))
                items.Add(_localization["ImportModeManualOnly"]);
            if (IsStale)
                items.Add(_localization["PortfolioMarketStale"]);
            if (IsPartial)
                items.Add(string.Format(_localization.Culture, _localization["PortfolioAssessmentPartial"],
                    _snapshot!.Summary.ValuedPositionCount, Rows.Count));
            if (Rows.Select(row => row.QuoteTime).Max() is DateTimeOffset latest)
                items.Add(PortfolioRow.LatestQuote(_localization, latest));
            return string.Join(" · ", items);
        }
    }

    private static bool UsesStoredQuote(PortfolioRow row) =>
        row.QuoteAvailability is QuoteAvailability.Cached or QuoteAvailability.Stale;

    public async Task InitializeAsync(LocalSettings preferences)
    {
        if (_initialized || _disposed)
            return;

        _initialized = true;
        UsePreferences(preferences);
        try
        {
            await ReloadLocalAsync();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            ShowError(DiagnosticEvent.WalletRead, error);
        }
        finally
        {
            SetLoading(false);
        }

        if (!_stop.IsCancellationRequested && _maintenanceTask is null)
            _maintenanceTask = RunMaintenanceAsync();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _localization.PropertyChanged -= OnLanguageChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async Task ReloadLocalAsync()
    {
        var recordHistory = !_importReloadPending;
        var result = await Task.Run(() => _services.Portfolio.Load(recordHistory), _stop);
        if (!_stop.IsCancellationRequested)
        {
            Apply(result);
            _importReloadPending = false;
        }
    }

    private void Apply(PortfolioSnapshot snapshot)
    {
        // Check the revision again after the result has crossed back to the presentation thread.
        if (!_services.Portfolio.IsCurrent(snapshot))
            throw new PortfolioSnapshotOutdatedException();

        _snapshot = snapshot;
        var selectedId = SelectedPosition?.Id;
        var previous = _rows.ToDictionary(row => row.Id);
        var rows = snapshot.Summary.Positions.Select(valuation =>
        {
            var quote = snapshot.Market.ForSymbol(valuation.Symbol);
            var manual = !snapshot.Market.CanUseApiFeatures(valuation.Symbol);
            return previous.TryGetValue(valuation.Id, out var row) && row.Matches(valuation, quote) && row.IsManualOnly == manual
                ? row : new PortfolioRow(valuation, quote, _localization, manual);
        }).ToArray();
        if (!_rows.SequenceEqual(rows))
        {
            _rows = rows;
            OnPropertyChanged(nameof(Rows));
            SelectedPosition = selectedId is int id ? rows.FirstOrDefault(row => row.Id == id) : null;
        }

        var distribution = CalculateDistribution(snapshot);
        if (!_distribution.SequenceEqual(distribution))
        {
            _distribution = distribution;
            OnPropertyChanged(nameof(Distribution));
        }

        OnPropertyChanged(nameof(TotalInvested));
        OnPropertyChanged(nameof(PortfolioValue));
        OnPropertyChanged(nameof(TotalProfit));
        OnPropertyChanged(nameof(TotalReturn));
        OnPropertyChanged(nameof(DistributionTotal));
        OnPropertyChanged(nameof(FinancialCoverage));
        OnPropertyChanged(nameof(HasPositions));
        OnPropertyChanged(nameof(HasDistribution));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsPartial));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Snapshot));
        UpdateCommands();
    }

    private static IReadOnlyList<PortfolioSlice> CalculateDistribution(PortfolioSnapshot snapshot)
    {
        var valuedTotal = snapshot.Summary.CurrentValue ?? snapshot.Summary.ValuedSubtotal;
        if (valuedTotal is not > 0m)
            return [];

        var positions = snapshot.Summary.Positions.Where(row => row.CurrentValue is > 0m).Select(row =>
        {
            var quote = snapshot.Market.ForSymbol(row.Symbol);
            var symbol = MarketPrice.NormalizeSymbol(row.Symbol) ?? row.Symbol ?? string.Empty;
            var resolvedAsset = quote.Error == MarketError.Ambiguous ? null : quote.Price?.Symbol;
            var identity = resolvedAsset is not null ? "market:" + resolvedAsset : PortfolioSlice.PositionIdentity(row.Id);
            var name = quote.Error == MarketError.Ambiguous ? $"{symbol} · #{row.Id}" : symbol;
            return new PortfolioAllocationInput(identity, name, row.CurrentValue!.Value);
        });

        return PortfolioAllocation.Divide(positions, valuedTotal)
            .OrderBy(slice => slice.Identity, StringComparer.Ordinal)
            .Select((slice, colorIndex) => new PortfolioSlice(slice.Symbol, slice.Value, slice.Percentage, colorIndex)
            {
                Identity = slice.Identity
            })
            .OrderByDescending(slice => slice.Value)
            .ToArray();
    }

    private void SetLoading(bool value)
    {
        if (SetProperty(ref _isLoading, value, nameof(IsLoading)))
        {
            OnPropertyChanged(nameof(StatusText));
            UpdateCommands();
        }
    }

    private void SetRefreshing(bool value)
    {
        if (SetProperty(ref _isRefreshing, value, nameof(IsRefreshing)))
        {
            OnPropertyChanged(nameof(StatusText));
            UpdateCommands();
        }
    }

    private void SetOperationBusy(bool value)
    {
        if (SetProperty(ref _isOperationBusy, value, nameof(IsOperationBusy)))
            UpdateCommands();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalizationSource.Culture))
            return;

        foreach (var row in Rows)
            row.RefreshLocalization();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(OperationNotice));
    }

    private void ShowNotice(string? key)
    {
        var version = ++_noticeVersion;
        _noticeKey = key;
        _operationError = null;
        UpdateNotice();
        if (key is not null)
            _ = ExpireNoticeAsync(version);
    }

    private async Task ExpireNoticeAsync(int version)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6), _clock, _stop);
            if (version == _noticeVersion)
                ShowNotice(null);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private void ShowError(DiagnosticEvent operation, Exception error)
    {
        var failure = OperationFailure.FromException(error);
        _services.Diagnostics.TryWrite(operation, error, reason: (int)failure.Kind);
        ShowError(failure.Kind);
    }

    private void ShowError(OperationError error)
    {
        _noticeVersion++;
        _noticeKey = null;
        _operationError = error;
        UpdateNotice();
    }

    private void UpdateNotice()
    {
        OnPropertyChanged(nameof(OperationNotice));
        OnPropertyChanged(nameof(IsOperationError));
        OnPropertyChanged(nameof(HasOperationNotice));
    }
}
