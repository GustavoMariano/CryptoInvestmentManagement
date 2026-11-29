using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.History;
using CryptoInvestmentManagement.Infra.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public enum HistoryPeriod { Days7, Days30, Days90, Year, All, Custom }
public enum HistoryScope { Portfolio, Asset, Position }
public enum HistoryMetric { Invested, Value, Profit, Return }

public sealed record HistoryPoint(DateOnly Date, decimal? Invested, decimal? Value, decimal? Profit, decimal? Return,
    HistoryCoverage Coverage, bool Stale, int? Positions = null)
{
    public decimal? For(HistoryMetric metric) => metric switch
    {
        HistoryMetric.Invested => Invested,
        HistoryMetric.Value => Value,
        HistoryMetric.Profit => Profit,
        _ => Return
    };
}

public sealed record HistoryRow(HistoryPoint Point, LocalizationSource Texts)
{
    public string Date => Point.Date.ToString("d", Texts.Culture);
    public string Invested => Format(Point.Invested);
    public string Value => Format(Point.Value);
    public string Profit => Format(Point.Profit);
    public string Return => PortfolioNumberConverter.Format(Point.Return, PortfolioNumberKind.Percent, Texts.Culture);
    public string State => Texts["Coverage" + Point.Coverage] + (Point.Stale ? " · " + Texts["PortfolioQuoteStale"] : "");
    public string Positions => Point.Positions?.ToString(Texts.Culture) ?? "—";

    private string Format(decimal? value) => PortfolioNumberConverter.Format(value, PortfolioNumberKind.Usd, Texts.Culture);
}

public sealed record HistoryPositionRow(HistoricalPosition Position, LocalizationSource Texts)
{
    public string Label => new PositionChoice(Position.PositionId, Position.Symbol).Label;
    public string Quantity => PortfolioNumberConverter.Format(Position.Quantity, PortfolioNumberKind.Quantity, Texts.Culture);
    public string Invested => PortfolioNumberConverter.Format(Position.InvestedUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string Value => PortfolioNumberConverter.Format(Position.ValueUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string Profit => PortfolioNumberConverter.Format(Position.ProfitUsd, PortfolioNumberKind.Usd, Texts.Culture);
    public string Return => PortfolioNumberConverter.Format(Position.ReturnPercentage, PortfolioNumberKind.Percent, Texts.Culture);
    public string Quote => PortfolioNumberConverter.Format(Position.QuoteUsd, PortfolioNumberKind.UnitUsd, Texts.Culture);
    public string State => Texts["HistoryQuote" + Position.QuoteState];
    public string MarketPair => Position.MarketPair ?? "—";
    public string QuoteTime => Position.QuoteAtUtc?.ToLocalTime().ToString("g", Texts.Culture) ?? "—";
}

public sealed partial class HistoryViewModel(LocalizationSource texts, DesktopServices services,
    Func<bool> isEnabled, Action openSettings) : FeaturePage(texts, services)
{
    private bool _dirty = true;
    private long _dataVersion;
    private HistorySnapshot? _details;
    [ObservableProperty] private HistoryPeriod _period = HistoryPeriod.Days30;
    [ObservableProperty] private HistoryScope _scope;
    [ObservableProperty] private HistoryMetric _metric = HistoryMetric.Value;
    [ObservableProperty] private DateTime? _from = DateTime.Today.AddDays(-29);
    [ObservableProperty] private DateTime? _through = DateTime.Today;
    [ObservableProperty] private string _reference = "";
    [ObservableProperty] private HistoryRow? _selectedRow;
    [ObservableProperty] private HistoryPositionRow? _selectedPosition;

    public IReadOnlyList<PageChoice<HistoryPeriod>> Periods => Choices<HistoryPeriod>("HistoryPeriod");
    public IReadOnlyList<PageChoice<HistoryScope>> Scopes => Choices<HistoryScope>("HistoryScope");
    public IReadOnlyList<PageChoice<HistoryMetric>> Metrics => Choices<HistoryMetric>("HistoryMetric");
    public IReadOnlyList<HistoryPoint> Points { get; private set; } = [];
    public IReadOnlyList<HistoryRow> Rows { get; private set; } = [];
    public IReadOnlyList<HistoryPositionRow> Details { get; private set; } = [];
    public bool IsCustom => Period == HistoryPeriod.Custom;
    public bool NeedsReference => Scope != HistoryScope.Portfolio;
    public bool HistoryDisabled => !isEnabled();
    public bool IsEmpty => Rows.Count == 0;
    public bool HasRows => !IsEmpty;
    public bool HasDetails => _details is not null;
    public string ReferenceLabel => Texts[Scope == HistoryScope.Asset ? "HistoryAssetSymbol" : "HistoryPositionId"];
    public string MetricLabel => Texts["HistoryMetric" + Metric];
    public string DetailHeading => _details is { Summary: var summary } ? string.Format(Texts.Culture, Texts["HistorySnapshotAt"],
        summary.ReferenceDate.ToString("d", Texts.Culture),
        summary.EvaluatedAtUtc.ToOffset(TimeSpan.FromMinutes(summary.LocalOffsetMinutes)).ToString("g", Texts.Culture),
        Texts["Coverage" + summary.Coverage],
        summary.PositionCount, summary.ValuedPositionCount) : "";

    partial void OnPeriodChanged(HistoryPeriod value) => OnPropertyChanged(nameof(IsCustom));
    partial void OnScopeChanged(HistoryScope value)
    {
        OnPropertyChanged(nameof(NeedsReference));
        OnPropertyChanged(nameof(ReferenceLabel));
    }
    partial void OnMetricChanged(HistoryMetric value) => OnPropertyChanged(nameof(MetricLabel));

    public void MarkDirty()
    {
        NotifyRecorded();
        _dataVersion++;
        Points = [];
        _details = null;
        PresentRows();
        PresentDetails();
        OnPropertyChanged(nameof(Points));
    }

    public void NotifyRecorded() => _dirty = true;

    public void Activate()
    {
        OnPropertyChanged(nameof(HistoryDisabled));
        if (_dirty && !IsBusy)
            RefreshCommand.Execute(null);
    }

    public void NotifyPreferences() => OnPropertyChanged(nameof(HistoryDisabled));

    public void Relocalize()
    {
        OnPropertyChanged(nameof(Periods));
        OnPropertyChanged(nameof(Scopes));
        OnPropertyChanged(nameof(Metrics));
        OnPropertyChanged(nameof(Period));
        OnPropertyChanged(nameof(Scope));
        OnPropertyChanged(nameof(Metric));
        OnPropertyChanged(nameof(ReferenceLabel));
        OnPropertyChanged(nameof(MetricLabel));
        PresentRows();
        PresentDetails();
        RelocalizeMessage();
    }

    [RelayCommand]
    private void GoToSettings() => openSettings();

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(DiagnosticEvent.WalletRead, async token =>
    {
        if (!TryBounds(out var from, out var through))
        {
            ShowPageMessage("HistoryBadRange");
            return;
        }

        var scope = Scope;
        var reference = Reference;
        if (scope == HistoryScope.Asset && MarketPrice.NormalizeSymbol(reference) is null)
        {
            ShowPageMessage("GoalInvalidAsset");
            return;
        }
        if (scope == HistoryScope.Position &&
            (!int.TryParse(reference, NumberStyles.None, Texts.Culture, out var id) || id <= 0))
        {
            ShowPageMessage("HistoryBadPosition");
            return;
        }

        var version = _dataVersion;
        var points = await Task.Run(() => Read(scope, reference, from, through), token);
        if (token.IsCancellationRequested || version != _dataVersion)
            return;

        Points = points;
        _dirty = false;
        _details = null;
        PresentRows();
        PresentDetails();
        OnPropertyChanged(nameof(Points));
    });

    [RelayCommand]
    private Task ShowDetailsAsync() => RunAsync(DiagnosticEvent.WalletRead, async token =>
    {
        if (SelectedRow is not { Point: { Date: var date } })
            return;
        var version = _dataVersion;
        var details = await Task.Run(() => Services.History.GetDetails(date), token);
        if (!token.IsCancellationRequested && version == _dataVersion)
        {
            _details = details;
            PresentDetails();
        }
    });

    [RelayCommand]
    private async Task UsePositionAsync()
    {
        if (SelectedPosition is not { Position: var row })
            return;
        Scope = HistoryScope.Position;
        Reference = row.PositionId.ToString(Texts.Culture);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task UseAssetAsync()
    {
        if (SelectedPosition is not { Position: var row })
            return;
        Scope = HistoryScope.Asset;
        Reference = row.Symbol;
        await RefreshAsync();
    }

    private IReadOnlyList<HistoryPoint> Read(HistoryScope scope, string reference, DateOnly? from, DateOnly? through) => scope switch
    {
        HistoryScope.Asset => Services.History.GetAssetSeries(reference, from, through).Select(row =>
            new HistoryPoint(row.Date, row.InvestedUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage,
                row.Coverage, row.UsesStaleQuotes)).ToArray(),
        HistoryScope.Position => Services.History.GetPositionSeries(int.Parse(reference, CultureInfo.InvariantCulture), from, through)
            .Select(row => new HistoryPoint(row.Date, row.Position.InvestedUsd, row.Position.ValueUsd,
                row.Position.ProfitUsd, row.Position.ReturnPercentage,
                row.Position.ValueUsd.HasValue ? HistoryCoverage.Complete : HistoryCoverage.Unavailable,
                row.Position.QuoteState == HistoryQuoteState.Stale)).ToArray(),
        _ => Services.History.GetSeries(from, through).Select(row =>
            new HistoryPoint(row.ReferenceDate, row.InvestedUsd, row.ValueUsd, row.ProfitUsd, row.ReturnPercentage,
                row.Coverage, row.UsesStaleQuotes, row.PositionCount)).ToArray()
    };

    private bool TryBounds(out DateOnly? from, out DateOnly? through)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        through = Period switch { HistoryPeriod.All => null, HistoryPeriod.Custom when Through is { } end => DateOnly.FromDateTime(end),
            HistoryPeriod.Custom => null, _ => today };
        from = Period switch
        {
            HistoryPeriod.Days7 => today.AddDays(-6),
            HistoryPeriod.Days30 => today.AddDays(-29),
            HistoryPeriod.Days90 => today.AddDays(-89),
            HistoryPeriod.Year => today.AddYears(-1).AddDays(1),
            HistoryPeriod.Custom when From is { } start => DateOnly.FromDateTime(start),
            _ => null
        };
        return Period != HistoryPeriod.Custom || (from.HasValue && through.HasValue && from <= through);
    }

    private IReadOnlyList<PageChoice<T>> Choices<T>(string prefix) where T : struct, Enum =>
        Enum.GetValues<T>().Select(value => new PageChoice<T>(value, prefix + value, Texts)).ToArray();

    private void PresentRows()
    {
        var selected = SelectedRow?.Point.Date;
        Rows = Points.Select(point => new HistoryRow(point, Texts)).Reverse().ToArray();
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasRows));
        SelectedRow = Rows.FirstOrDefault(row => row.Point.Date == selected) ?? Rows.FirstOrDefault();
    }

    private void PresentDetails()
    {
        var selected = SelectedPosition?.Position.PositionId;
        Details = _details?.Positions.Select(row => new HistoryPositionRow(row, Texts)).ToArray() ?? [];
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(DetailHeading));
        SelectedPosition = Details.FirstOrDefault(row => row.Position.PositionId == selected) ?? Details.FirstOrDefault();
    }
}
