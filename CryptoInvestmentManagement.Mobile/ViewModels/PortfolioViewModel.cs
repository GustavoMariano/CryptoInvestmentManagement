using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class PortfolioViewModel : ObservableObject
{
    private static readonly PositionSort[] Sorts =
    [
        PositionSort.Symbol, PositionSort.CurrentValue, PositionSort.Return, PositionSort.Quantity, PositionSort.Invested,
        PositionSort.Average, PositionSort.Quote, PositionSort.Profit, PositionSort.AssetWeight, PositionSort.InvestedWeight,
        PositionSort.Target
    ];

    private readonly MobilePreferences _preferences;
    private readonly PortfolioState _state;
    private readonly MobileServices _services;
    private bool _refreshing;
    private string? _refreshError;
    private int _sortIndex = 1;
    private bool _descending = true;
    private bool _expanded = true;
    private AllocationItem? _selectedAllocation;

    public PortfolioViewModel(MobilePreferences preferences, PortfolioState state, MobileServices services, Func<Task> add,
        Func<int, Task> showDetails, Func<IReadOnlyList<AllocationItem>, Task> showAllocation, DataManagementViewModel data,
        Func<Task> import)
    {
        _preferences = preferences;
        _state = state;
        _services = services;
        Data = data;
        AddCommand = new AsyncRelayCommand(add, () => _state.Snapshot is not null);
        ImportCommand = new AsyncRelayCommand(import, () => _state.Snapshot is not null);
        OpenPositionCommand = new AsyncRelayCommand<int>(id => showDetails(id));
        ShowAllocationCommand = new AsyncRelayCommand(() => showAllocation(Allocation));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        ToggleAllocation = new RelayCommand(() =>
        {
            _expanded = !_expanded;
            OnPropertyChanged(nameof(Expanded));
            OnPropertyChanged(nameof(AllocationToggle));
        });
        ToggleSort = new RelayCommand(() =>
        {
            _descending = !_descending;
            UpdateRows();
            OnPropertyChanged(nameof(SortDirection));
            OnPropertyChanged(nameof(SortDirectionLabel));
        });
        state.PropertyChanged += (_, _) => UpdatePresentation();
        preferences.PropertyChanged += (_, _) => UpdatePresentation();
        UpdatePresentation();
    }

    public IAsyncRelayCommand AddCommand { get; }
    public IAsyncRelayCommand ImportCommand { get; }
    public string ImportLabel => Text("ImportTitle");
    public DataManagementViewModel Data { get; }
    public IAsyncRelayCommand<int> OpenPositionCommand { get; }
    public IAsyncRelayCommand ShowAllocationCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand ToggleAllocation { get; }
    public IRelayCommand ToggleSort { get; }
    public IReadOnlyList<PositionRow> Rows { get; private set; } = [];
    public IReadOnlyList<AllocationItem> Allocation { get; private set; } = [];
    public IReadOnlyList<AllocationItem> VisibleAllocation { get; private set; } = [];
    public bool HasMoreAssets => Allocation.Count > VisibleAllocation.Count;
    public AllocationItem? SelectedAllocation => _selectedAllocation;
    public bool ShowsAllocationSelection => _selectedAllocation is not null;
    public bool HasAllocation => Allocation.Count > 0;
    public bool Expanded => _expanded;
    public bool IsLoading => _state.IsLoading;
    public bool HasPositions => Summary is { Positions.Count: > 0 };
    public bool IsEmpty => Summary is { Positions.Count: 0 };
    public bool HasError => !_state.IsLoading && Summary is null;
    public bool IsProfit => Summary?.Consolidated.Profit is > 0m;
    public bool IsLoss => Summary?.Consolidated.Profit is < 0m;
    public string Title => Text("Portfolio");
    public string AddLabel => Text("PositionAdd");
    public string FirstPositionLabel => Text("PositionAddFirst");
    public string RefreshLabel => Text("QuotesRefresh");
    public string LoadingLabel => Text("Loading");
    public string EmptyTitle => Text("PortfolioEmpty");
    public string EmptyDetail => Text("PositionEmptyDetail");
    public string ErrorLabel => Text("StorageError");
    public string ErrorDetail => Text("StorageErrorDetail");
    public string TotalLabel => Text("PortfolioTotal");
    public string CapitalLabel => Text("PositionInvested");
    public string ProfitLabel => Text("PositionProfit");
    public string ReturnLabel => Text("PositionReturn");
    public string DistributionLabel => Text("PortfolioAllocation");
    public string PositionsLabel => Text("PortfolioPositions");
    public string SortLabel => Text("PositionsSort");
    public string SortDirection => _descending ? "↓" : "↑";
    public string SortDirectionLabel => Text(_descending ? "PositionsDescending" : "PositionsAscending");
    public string AllocationToggle => Text(_expanded ? "AllocationHide" : "AllocationShow");
    public string AllAssetsLabel => string.Format(_preferences.Culture, Text("AllocationAll"), Allocation.Count);
    public string ValuedTotal => Money(Summary?.Consolidated.Value);
    public string Invested => Money(Summary?.Consolidated.Invested);
    public string Profit => Money(Summary?.Consolidated.Profit);
    public string Return => PortfolioPresentation.Percent(Summary?.Consolidated.Return, _preferences.Culture);
    public string FinancialCoverage => Summary is { Positions.Count: > 0 } s &&
        (s.Consolidated.MatchedCount < s.Positions.Count || s.Consolidated.HasEstimatedCost)
        ? string.Format(_preferences.Culture, Text("PortfolioFinancialCoverage"),
            s.Consolidated.CostCount, s.ValuedPositionCount, s.Consolidated.MatchedCount, s.Positions.Count) +
            (s.Consolidated.HasEstimatedCost ? " · " + Text("PortfolioFinancialEstimated") : "") +
            (s.Consolidated.Invested is > 0m && s.Consolidated.CostCount < s.Positions.Count
                ? " · " + Text("PortfolioInvestedWeightPartial") : "") : "";
    public bool HasFinancialCoverage => FinancialCoverage.Length > 0;
    public bool IsPartial => Summary is { } summary && PortfolioPresentation.Coverage(summary) == PortfolioCoverage.Partial;
    public string Subtotal => string.Format(_preferences.Culture, Text("ValuedSubtotal"), Money(Summary?.ValuedSubtotal));
    public string QuoteDate => _state.Snapshot is { } snapshot && PortfolioPresentation.LatestQuote(snapshot) is { } date
        ? string.Format(_preferences.Culture, Text("QuoteDate"), date.ToLocalTime().ToString("g", _preferences.Culture))
        : Text("QuoteDateMissing");
    public string QuoteSummary
    {
        get
        {
            if (_state.Snapshot is not { } snapshot)
                return "";

            var summary = Text("Coverage" + PortfolioPresentation.Coverage(snapshot.Summary));
            var coverage = string.Format(_preferences.Culture, summary, snapshot.Summary.ValuedPositionCount,
                snapshot.Summary.Positions.Count);
            var market = snapshot.Market;
            var state = PortfolioPresentation.IsOffline(market) ? "QuotesOffline" :
                market.UpdateState == MarketUpdateState.Failed ? "QuotesFailed" :
                market.UpdateState == MarketUpdateState.Partial ? "QuotesPartial" :
                market.UpdateState == MarketUpdateState.Updated ? "QuotesUpdated" :
                PortfolioPresentation.LatestQuote(snapshot).HasValue && !snapshot.HasStalePrices ? "QuoteCached" : null;
            if (state is not null)
                coverage += " · " + Text(state);
            if (snapshot.HasStalePrices)
                coverage += " · " + Text("QuoteStale");
            return coverage;
        }
    }

    public string? RefreshError => _refreshError is { } key ? Text(key) : null;
    public bool ShowsRefreshError => _refreshError is not null;
    public IReadOnlyList<string> SortLabels => Sorts.Select(sort => Text("Sort" + sort)).ToArray();
    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value >= 0 && value < Sorts.Length && SetProperty(ref _sortIndex, value))
                UpdateRows();
        }
    }

    public bool IsRefreshing
    {
        get => _refreshing;
        set => SetProperty(ref _refreshing, value);
    }

    public void SelectAllocation(AllocationItem item)
    {
        _selectedAllocation = item;
        OnPropertyChanged(nameof(SelectedAllocation));
        OnPropertyChanged(nameof(ShowsAllocationSelection));
    }

    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        _refreshError = null;
        OnPropertyChanged(nameof(ShowsRefreshError));
        try
        {
            if (!await Task.Run(_services.RefreshAsync))
                _refreshError = "QuotesFailed";
        }
        finally
        {
            IsRefreshing = false;
            OnPropertyChanged(nameof(RefreshError));
            OnPropertyChanged(nameof(ShowsRefreshError));
        }
    }

    private PortfolioSummary? Summary => _state.Snapshot?.Summary;
    private string Text(string key) => _preferences.Text(key);
    private string Money(decimal? value) => PortfolioPresentation.Money(value, _preferences.Culture);

    private void UpdateRows()
    {
        Rows = _state.Snapshot is { } snapshot
            ? PortfolioPresentation.Sort(snapshot.Summary.Positions, Sorts[SortIndex], _descending, _preferences.Culture)
                .Select(row => new PositionRow(row, snapshot.Market.ForSymbol(row.Symbol), _preferences.Culture)).ToArray()
            : [];
        OnPropertyChanged(nameof(Rows));
    }

    private void UpdatePresentation()
    {
        UpdateRows();
        var identity = SelectedAllocation?.Row.Slice.Identity;
        var allocation = _state.Snapshot is { } snapshot ? PortfolioPresentation.Allocation(snapshot) : [];
        var culture = _preferences.Culture;
        if (!Allocation.Select(item => item.Row).SequenceEqual(allocation) || Allocation.FirstOrDefault()?.Culture != culture)
        {
            Allocation = allocation.Select(row => new AllocationItem(row, culture)).ToArray();
            VisibleAllocation = Allocation.Take(5).ToArray();
            _selectedAllocation = Allocation.FirstOrDefault(item => item.Row.Slice.Identity == identity);
        }

        AddCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }
}

internal sealed record PositionRow(PositionValuation Value, QuoteStatus Quote, CultureInfo Culture)
{
    public string Symbol => PortfolioPresentation.Symbol(Value, Culture);
    public string Amount => PortfolioPresentation.Quantity(Value.Quantity, Culture);
    public string MarketValue => PortfolioPresentation.Money(Value.CurrentValue, Culture);
    public string Return => PortfolioPresentation.Percent(Value.ReturnPercentage, Culture);
    public bool IsProfit => Value.ReturnPercentage is > 0m;
    public bool IsLoss => Value.ReturnPercentage is < 0m;
    public bool HasMissingValue => Value.CurrentValue is null;
    public bool HasValue => !HasMissingValue;
    public string QuoteLabel => PortfolioPresentation.Quote(Quote, Culture);
    public string AccessibilityLabel => string.Format(Culture, Resources.Localization.MobileText.Get("PositionRowAnnouncement", Culture),
        Symbol, Amount, MarketValue, Return, QuoteLabel);
}

internal sealed record AllocationItem(AllocationRow Row, CultureInfo Culture)
{
    public string LegendLabel => $"{Symbol}\n{Percentage} · {Value}";
    public string Symbol => Row.Slice.Symbol;
    public string Value => PortfolioPresentation.Money(Row.Slice.Value, Culture);
    public string Percentage => PortfolioPresentation.Percent(Row.Slice.Percentage, Culture);
    public Color Marker => Color.FromArgb(Row.Color);
    public string AccessibilityLabel => $"{Symbol}, {Value}, {Percentage}";
}
