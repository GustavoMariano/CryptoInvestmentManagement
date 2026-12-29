using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class PositionDetailsViewModel : ObservableObject
{
    private readonly int _id;
    private readonly MobilePreferences _preferences;
    private readonly PortfolioState _state;
    private readonly MobileServices _services;
    private string? _error;
    private bool _exact;

    public PositionDetailsViewModel(int id, MobilePreferences preferences, PortfolioState state, MobileServices services,
        Func<PositionValuation, PortfolioSnapshot, Task> edit, Func<string, Task<bool>> confirm, Func<Task> close,
        Func<PositionValuation, Task> quote)
    {
        _id = id;
        _preferences = preferences;
        _state = state;
        _services = services;
        QuoteCommand = new AsyncRelayCommand(() => Row is { } row ? quote(row) : Task.CompletedTask, () => Row is not null);
        EditCommand = new AsyncRelayCommand(() => Row is { } row && _state.Snapshot is { } snapshot ? edit(row, snapshot)
            : Task.CompletedTask, () => Row is not null);
        DeleteCommand = new AsyncRelayCommand(async () =>
        {
            if (Row is not { } row || _state.Snapshot is not { } expected || !await confirm(Symbol))
                return;

            var result = await Task.Run(() => _services.DeletePositionAsync(row.Id, expected));
            if (result == PositionWriteResult.Saved)
                await close();
            else
            {
                _error = PortfolioPresentation.WriteMessage(result);
                Update();
            }
        }, () => Row is not null);
        TogglePrecisionCommand = new RelayCommand(() =>
        {
            _exact = !_exact;
            Update();
        });
    }

    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand QuoteCommand { get; }
    public string QuoteLabel => _preferences.Text("ManualTitle");
    public IAsyncRelayCommand DeleteCommand { get; }
    public IRelayCommand TogglePrecisionCommand { get; }
    public string PrecisionLabel => _preferences.Text(_exact ? "CompactValues" : "ExactValues");
    public string Title => _preferences.Text("PositionDetails");
    public string Symbol => Row is { } row ? PortfolioPresentation.Symbol(row, _preferences.Culture) : _preferences.Text("PositionMissing");
    public string EditLabel => _preferences.Text("PositionEdit");
    public string DeleteLabel => _preferences.Text("PositionDelete");
    public string? Error => _error is { } key ? _preferences.Text(key) : null;
    public bool HasError => _error is not null;
    public bool HasPosition => Row is not null;
    public IReadOnlyList<PositionDetail> Fields => Row is { } row ? FieldsFor(row, _state.Snapshot!, _preferences.Culture, _exact) : [];

    private PositionValuation? Row => PortfolioPresentation.Find(_state.Snapshot, _id);

    public void Update()
    {
        EditCommand.NotifyCanExecuteChanged();
        QuoteCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }

    public static IReadOnlyList<PositionDetail> FieldsFor(PositionValuation row, PortfolioSnapshot snapshot, CultureInfo culture, bool exact = false)
    {
        var quote = snapshot.Market.ForSymbol(row.Symbol);
        var description = PortfolioPresentation.Quote(quote, culture);
        if (!snapshot.Market.CanUseApiFeatures(row.Symbol) && quote.ManualQuote is null)
            description = Resources.Localization.MobileText.Get("ImportModeManualOnly", culture) + " · " + description;
        if (quote.QuotedAtUtc is { } at)
            description += Environment.NewLine + at.ToLocalTime().ToString("g", culture);
        if (quote.ManualQuote is { } manual)
            description += Environment.NewLine + manual.Source;

        return
        [
            Field("PositionSymbol", PortfolioPresentation.Symbol(row, culture)),
            Field("PositionQuantity", PortfolioPresentation.Quantity(row.Quantity, culture, exact)),
            Field("PositionQuote", PortfolioPresentation.Unit(row.UnitPriceUsd, culture, exact)),
            Field("PositionAverage", PortfolioPresentation.Unit(row.AveragePurchaseValue, culture, exact)),
            Field("PositionInvested", Money(row.AmountInvested)),
            .. row.Acquisition is { } acquisition
                ? new[]
                {
                    Field("PositionAcquired", PortfolioPresentation.Quantity(acquisition.AcquiredQuantity, culture, exact)),
                    Field("PositionSold", PortfolioPresentation.Quantity(acquisition.SoldQuantity, culture, exact)),
                    Field("PositionOutlay", Money(acquisition.OutlayUsd)),
                    Field("PositionKnownCostSubtotal", Money(acquisition.KnownRemainingUsd)),
                    Field("PositionCostQuality", Resources.Localization.MobileText.Get(!row.AmountInvested.HasValue
                        ? acquisition is { Estimated: true, KnownRemainingUsd: not null }
                            ? "PositionCostPartialEstimated" : "PositionCostUnknown"
                        : acquisition.Estimated ? "PositionCostEstimated" : "PositionCostCalculated", culture))
                }
                : Array.Empty<PositionDetail>(),
            Field("PositionValue", Money(row.CurrentValue)),
            Field("PositionProfit", Money(row.UnrealizedProfit), row.UnrealizedProfit),
            Field("PositionReturn", Percent(row.ReturnPercentage), row.ReturnPercentage),
            Field("PositionInvestedWeight", Percent(row.InvestedWeightPercentage) +
                (row.InvestedWeightPercentage.HasValue && snapshot.Summary.Consolidated.CostCount < snapshot.Summary.Positions.Count
                    ? " · " + Resources.Localization.MobileText.Get("PortfolioInvestedWeightPartial", culture) : "")),
            Field("PositionAssetWeight", Percent(row.AssetWeightPercentage)),
            Field("PositionTarget", Money(row.TargetProfitPrice == 0m ? null : row.TargetProfitPrice)),
            Field("PositionQuoteState", description)
        ];

        string Money(decimal? value) => PortfolioPresentation.Money(value, culture, exact);
        string Percent(decimal? value) => PortfolioPresentation.Percent(value, culture, compact: !exact);
        PositionDetail Field(string key, string value, decimal? direction = null) =>
            new(Resources.Localization.MobileText.Get(key, culture), value, direction is > 0m, direction is < 0m);
    }
}

internal sealed record PositionDetail(string Label, string Value, bool IsProfit, bool IsLoss);
