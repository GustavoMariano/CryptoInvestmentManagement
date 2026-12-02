using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Presentation;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Maui;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class HistoryPage : FinancialPage
{
    private readonly MobileServices _services;
    private readonly PortfolioState _state;
    private readonly Func<Task> _openSettings;
    private readonly VerticalStackLayout _filters = Stack();
    private readonly VerticalStackLayout _recording = Stack();
    private readonly VerticalStackLayout _output = Stack();
    private readonly Label _error = LabelFor(null, "ValidationText", "HistoryError");
    private readonly Label _chartTitle = LabelFor(null, "SectionTitle", "HistoryMetricTitle");
    private readonly Label _selection = LabelFor(null, "Caption", "HistoryChartSelection");
    private readonly CartesianChart _chart = new() { HeightRequest = 215, AutomationId = "HistoryChart" };
    private HistoryPeriod _period = HistoryPeriod.Days30;
    private HistoryMetric _metric = HistoryMetric.Value;
    private HistoryScope _scope;
    private DateOnly _start = DateOnly.FromDateTime(DateTime.Today.AddDays(-29));
    private DateOnly _end = DateOnly.FromDateTime(DateTime.Today);
    private string _reference = "";
    private HistoryQuery? _applied;
    private HistoryPeriod _appliedPeriod = HistoryPeriod.Days30;
    private IReadOnlyList<HistoryPoint> _points = [];
    private int _version;
    private int _rowLimit = 20;
    private DateOnly? _selectedDate;

    public HistoryPage(MobilePreferences preferences, MobileServices services, PortfolioState state, Func<Task> openSettings)
        : base(preferences, "History", state)
    {
        _services = services;
        _state = state;
        _openSettings = openSettings;
        Body.Add(_recording);
        Body.Add(Card(_filters));
        Body.Add(_error);
        Body.Add(_output);
        _chart.AnimationsSpeed = TimeSpan.Zero;
        _chart.TooltipPosition = LiveChartsCore.Measure.TooltipPosition.Hidden;
        _chart.SetAppThemeColor(BackgroundColorProperty, ColorFor("LightSurface"), ColorFor("DarkSurface"));
        _chart.DataPointerDown += (_, hits) =>
        {
            if (hits.FirstOrDefault()?.Context.DataSource is ObservablePoint { X: double day })
            {
                _selectedDate = DateOnly.FromDayNumber((int)day);
                ShowSelection();
            }
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Application.Current!.RequestedThemeChanged += ThemeChanged;
    }

    protected override void OnDisappearing()
    {
        Application.Current!.RequestedThemeChanged -= ThemeChanged;
        _version++;
        base.OnDisappearing();
    }

    private void ThemeChanged(object? sender, AppThemeChangedEventArgs args) => UpdateChart();

    protected override void OnLocaleChanged()
    {
        RenderFilters();
        RenderRecording();
        RenderOutput();
    }

    protected override void OnPortfolioChanged()
    {
        RenderRecording();
        if (_state.Snapshot is not null)
        {
            var query = _applied is { } previous && _appliedPeriod != HistoryPeriod.Custom
                ? HistoryQuery.For(previous.Scope, previous.Reference, _appliedPeriod, Today(), _start, _end)
                : _applied ?? CurrentQuery();
            _ = LoadAsync(query, _applied is null ? _period : _appliedPeriod);
        }
        else
            _error.Text = T(_state.IsLoading ? "FinanceLoading" : "FinanceReadError");
    }

    private void RenderRecording()
    {
        _recording.Clear();
        if (!Preferences.Settings.PortfolioHistoryEnabled)
            _recording.Add(Card(Stack(LabelFor(T("HistoryDisabledMessage"), "MutedText", "HistoryDisabled"),
                Action(T("Settings"), "HistorySettings", new AsyncRelayCommand(_openSettings)))));
    }

    private void RenderFilters()
    {
        _filters.Clear();
        var period = Filter("HistoryPeriod", _period, value => { _period = value; RenderFilters(); });
        var scope = Filter("HistoryScope", _scope, value =>
        {
            _scope = value;
            _reference = "";
            RenderFilters();
        });
        var metric = Filter("HistoryMetric", _metric, value =>
        {
            _metric = value;
            RenderOutput();
        });
        var selectors = new Grid { ColumnSpacing = 8, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)] };
        selectors.Add(period);
        selectors.Add(scope, 1);
        _filters.Add(selectors);
        _filters.Add(metric);
        if (_scope != HistoryScope.Portfolio)
        {
            var key = _scope == HistoryScope.Asset ? "HistoryAssetSymbol" : "HistoryPositionId";
            var reference = Input(T(key), "HistoryReference", _reference, decimalInput: _scope == HistoryScope.Position);
            reference.TextChanged += (_, args) => _reference = args.NewTextValue ?? "";
            _filters.Add(Field(T(key), reference));
        }

        if (_period == HistoryPeriod.Custom)
        {
            var dates = new Grid { ColumnSpacing = 8, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)] };
            dates.Add(DateField("HistoryFrom", _start, date => _start = date));
            dates.Add(DateField("HistoryThrough", _end, date => _end = date), 1);
            _filters.Add(dates);
        }
        _filters.Add(Action(T("HistoryApply"), "HistoryApply", new AsyncRelayCommand(() => LoadAsync(CurrentQuery(), _period)), true));
    }

    private View Filter<TChoice>(string key, TChoice chosen, Action<TChoice> changed) where TChoice : struct, Enum
    {
        var items = Enum.GetValues<TChoice>();
        var picker = Choice(T(key), key);
        picker.ItemsSource = items.Select(item => T(key + item)).ToArray();
        picker.SelectedIndex = Array.IndexOf(items, chosen);
        picker.SelectedIndexChanged += (_, _) => { if (picker.SelectedIndex >= 0) changed(items[picker.SelectedIndex]); };
        return Field(T(key), picker);
    }

    private View DateField(string key, DateOnly date, Action<DateOnly> set)
    {
        var picker = new DatePicker { Date = date.ToDateTime(TimeOnly.MinValue), AutomationId = key, Format = Preferences.Culture.DateTimeFormat.ShortDatePattern };
        picker.DateSelected += (_, args) => { if (args.NewDate is DateTime next) set(DateOnly.FromDateTime(next)); };
        return Field(T(key), picker);
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Today);
    private HistoryQuery CurrentQuery() => HistoryQuery.For(_scope, _reference, _period, Today(), _start, _end);

    private async Task LoadAsync(HistoryQuery query, HistoryPeriod period)
    {
        var version = ++_version;
        if (query.Error is { } error)
        {
            _error.Text = T(error);
            return;
        }
        try
        {
            _error.Text = null;
            var entries = await Task.Run(() => _services.ReadLocalAsync(() => query.Read(_services.History)));
            if (version != _version || !IsActive)
                return;

            if (_applied != query)
            {
                _selectedDate = null;
                _rowLimit = 20;
            }
            _applied = query;
            _appliedPeriod = period;
            _points = entries;
            RenderOutput();
        }
        catch (Exception problem)
        {
            _services.Diagnostics.TryWrite(DiagnosticEvent.HistoryRead, problem);
            if (version == _version && IsActive)
                _error.Text = T("FinanceReadError");
        }
    }

    private void RenderOutput()
    {
        _output.Clear();
        if (_points.Count == 0)
        {
            _output.Add(LabelFor(T("HistoryEmpty"), "MutedText", "HistoryEmpty"));
            return;
        }

        _chartTitle.Text = T("HistoryMetric" + _metric);
        // Reparenting a chart across reloads must release its previous layout first.
        if (_chart.Parent is Layout previous)
            previous.Clear();
        _output.Add(Card(Stack(_chartTitle, _chart, _selection, LabelFor(T("HistoryChartGaps"), "Caption"),
            Action(T("HistoryDetails"), "HistoryPointDetails",
                new AsyncRelayCommand(() => _selectedDate is { } date ? OpenDetailsAsync(date) : Task.CompletedTask)))));
        UpdateChart();
        ShowSelection();

        foreach (var point in _points.Reverse().Take(_rowLimit))
        {
            var row = Action($"{point.Date.ToString("d", Preferences.Culture)} · {MetricValue(point.For(_metric))}\n{Coverage(point)}",
                "HistoryRow", new AsyncRelayCommand(() => OpenDetailsAsync(point.Date)));
            _output.Add(row);
        }
        if (_points.Count > _rowLimit)
            _output.Add(Action(T("HistoryMore"), "HistoryMore", new RelayCommand(() => { _rowLimit += 20; RenderOutput(); })));
    }

    private void ShowSelection()
    {
        var point = _points.FirstOrDefault(row => row.Date == _selectedDate) ?? _points.LastOrDefault();
        _selectedDate = point?.Date;
        _selection.Text = point is null ? null : $"{point.Date.ToString("d", Preferences.Culture)} · {MetricValue(point.For(_metric))} · {Coverage(point)}";
    }

    private string MetricValue(decimal? value) => Number(value, _metric == HistoryMetric.Return ? FinancialNumberKind.Percent : FinancialNumberKind.Usd);
    private string Coverage(HistoryPoint point) => T("FinanceCoverage" + point.Coverage) +
        (point.Stale ? " · " + T("GoalQualityStale") : "");

    private void UpdateChart()
    {
        if (_points.Count == 0)
            return;
        bool dark = Application.Current!.RequestedTheme == AppTheme.Dark;
        var text = new SolidColorPaint(ToSkia(ColorFor(dark ? "DarkText" : "LightText")));
        var line = ToSkia(ColorFor(dark ? "DarkPrimary" : "LightPrimary"));
        _chart.XAxes = [new Axis
        {
            MinStep = 1, LabelsPaint = text, TextSize = 10,
            MinLimit = _points[0].Date.DayNumber - 0.3, MaxLimit = _points[^1].Date.DayNumber + 0.3,
            Labeler = value => value >= 0 && value <= DateOnly.MaxValue.DayNumber
                ? DateOnly.FromDayNumber((int)Math.Round(value)).ToString(Preferences.Culture.Name == "pt-BR" ? "dd/MM" : "M/d", Preferences.Culture) : ""
        }];
        _chart.YAxes = [new Axis
        {
            LabelsPaint = new SolidColorPaint(text.Color), TextSize = 10,
            Labeler = value => value.ToString("0.##", Preferences.Culture) + (_metric == HistoryMetric.Return ? "%" : "")
        }];
        _chart.Series = HistoryQuery.Runs(_points, _metric).Select(run => (ISeries)new LineSeries<ObservablePoint>
        {
            Values = run.Select(point => new ObservablePoint(point.Date.DayNumber, (double)point.For(_metric)!.Value)).ToArray(),
            Fill = null, Stroke = new SolidColorPaint(line, 2), GeometryFill = new SolidColorPaint(line),
            GeometryStroke = null, GeometrySize = 9, LineSmoothness = 0
        }).ToArray();
    }

    private static SKColor ToSkia(Color color) => new((byte)(color.Red * 255), (byte)(color.Green * 255), (byte)(color.Blue * 255));

    private async Task OpenDetailsAsync(DateOnly date)
    {
        var scope = _applied?.Scope ?? HistoryScope.Portfolio;
        var reference = _applied?.Reference;
        HistorySnapshot? snapshot;
        try { snapshot = await Task.Run(() => _services.ReadLocalAsync(() => _services.History.GetDetails(date))); }
        catch (Exception error)
        {
            _services.Diagnostics.TryWrite(DiagnosticEvent.HistoryRead, error);
            _error.Text = T("FinanceReadError");
            return;
        }
        if (!IsActive || snapshot is null)
            return;

        await Navigation.PushAsync(new HistoryDetailPage(Preferences, snapshot, scope, reference, _state,
            async (nextScope, nextReference) =>
            {
                _scope = nextScope;
                _reference = nextReference;
                _applied = CurrentQuery();
                _appliedPeriod = _period;
                await Navigation.PopAsync();
                RenderFilters();
            }));
    }
}

internal sealed class HistoryDetailPage : FinancialPage
{
    private readonly HistorySnapshot _snapshot;
    private readonly HistoryScope _scope;
    private readonly string? _reference;
    private readonly PortfolioState _state;
    private readonly Func<HistoryScope, string, Task> _browse;
    private readonly VerticalStackLayout _details = Stack();
    private bool _exact;

    public HistoryDetailPage(MobilePreferences preferences, HistorySnapshot snapshot, HistoryScope scope, string? reference,
        PortfolioState state, Func<HistoryScope, string, Task> browse)
        : base(preferences, "HistorySnapshotDetails", parentKey: "History")
    {
        (_snapshot, _scope, _reference, _state, _browse) = (snapshot, scope, reference, state, browse);
        Body.Add(_details);
    }

    protected override void OnLocaleChanged()
    {
        _details.Clear();
        var summary = _snapshot.Summary;
        var local = summary.EvaluatedAtUtc.ToOffset(TimeSpan.FromMinutes(summary.LocalOffsetMinutes));
        _details.Add(Card(Stack(LabelFor(summary.ReferenceDate.ToString("D", Preferences.Culture), "SectionTitle"),
            LabelFor(local.ToString("g", Preferences.Culture) + " · UTC" + local.ToString("zzz", Preferences.Culture), "Caption"),
            LabelFor(T("FinanceCoverage" + summary.Coverage) + (summary.UsesStaleQuotes ? " · " + T("GoalQualityStale") : ""), "Caption"),
            LabelFor(string.Format(Preferences.Culture, T("HistoryValuedCount"), summary.ValuedPositionCount, summary.PositionCount), "Caption"),
            Totals(summary.InvestedUsd, summary.ValueUsd, summary.ProfitUsd, summary.ReturnPercentage),
            Value(T("HistoryValuedSubtotal"), Number(summary.ValuedSubtotalUsd, exact: _exact)),
            Action(T(_exact ? "CompactValues" : "ExactValues"), "HistoryPrecision",
                new RelayCommand(() => { _exact = !_exact; OnLocaleChanged(); })))));
        if (_scope == HistoryScope.Asset && _reference is { } symbol && HistoryEvaluation.ForAsset(_snapshot, symbol) is { } asset)
            _details.Add(Card(Stack(LabelFor(symbol, "SectionTitle"),
                Value(T("PositionQuantity"), Number(asset.Quantity, FinancialNumberKind.Quantity, _exact)),
                Totals(asset.InvestedUsd, asset.ValueUsd, asset.ProfitUsd, asset.ReturnPercentage),
                LabelFor(T("FinanceCoverage" + asset.Coverage), "Caption"))));

        foreach (var row in _snapshot.Positions)
            _details.Add(PositionCard(row, local.Offset));
    }

    private View Totals(decimal? invested, decimal? value, decimal? profit, decimal? returns) =>
        Stack(Value(T("HistoryMetricInvested"), Number(invested, exact: _exact)),
            Value(T("HistoryMetricValue"), Number(value, exact: _exact)),
            Value(T("HistoryMetricProfit"), Number(profit, exact: _exact)),
            Value(T("HistoryMetricReturn"), Number(returns, FinancialNumberKind.Percent, _exact)));

    private Border PositionCard(HistoricalPosition row, TimeSpan offset)
    {
        var card = Stack(LabelFor($"{row.Symbol} · #{row.PositionId}", "SectionTitle"),
            Value(T("PositionQuantity"), Number(row.Quantity, FinancialNumberKind.Quantity, _exact)),
            Value(T("PositionAverage"), Number(row.AveragePriceUsd, FinancialNumberKind.UnitUsd, _exact)),
            Value(T("PositionQuote"), Number(row.QuoteUsd, FinancialNumberKind.UnitUsd, _exact)),
            Totals(row.InvestedUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage),
            LabelFor(T("HistoryQuote" + row.QuoteState), "Caption"));
        if (row.MarketPair is { } pair)
            card.Add(Value(T("HistoryMarketPair"), pair));
        if (row.QuoteAtUtc is { } quoted)
            card.Add(Value(T("HistoryQuoteTime"), quoted.ToOffset(offset).ToString("g", Preferences.Culture)));
        if (_state.Snapshot is { } current && PortfolioPresentation.Find(current, row.PositionId) is null)
            card.Add(LabelFor(T("HistoryDeletedPosition"), "Caption"));
        card.Add(Action(T("HistoryUseAsset"), "HistoryUseAsset", new AsyncRelayCommand(() => _browse(HistoryScope.Asset, row.Symbol))));
        card.Add(Action(T("HistoryUsePosition"), "HistoryUsePosition", new AsyncRelayCommand(() => _browse(HistoryScope.Position,
            row.PositionId.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        return Card(card);
    }
}
