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

    public PositionDetailsViewModel(int id, MobilePreferences preferences, PortfolioState state, MobileServices services,
        Func<PositionValuation, PortfolioSnapshot, Task> edit, Func<string, Task<bool>> confirm, Func<Task> close)
    {
        _id = id;
        _preferences = preferences;
        _state = state;
        _services = services;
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
    }

    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public string Title => _preferences.Text("PositionDetails");
    public string Symbol => Row is { } row ? PortfolioPresentation.Symbol(row, _preferences.Culture) : _preferences.Text("PositionMissing");
    public string EditLabel => _preferences.Text("PositionEdit");
    public string DeleteLabel => _preferences.Text("PositionDelete");
    public string? Error => _error is { } key ? _preferences.Text(key) : null;
    public bool HasError => _error is not null;
    public bool HasPosition => Row is not null;
    public IReadOnlyList<PositionDetail> Fields => Row is { } row ? FieldsFor(row, _state.Snapshot!, _preferences.Culture) : [];

    private PositionValuation? Row => PortfolioPresentation.Find(_state.Snapshot, _id);

    public void Update()
    {
        EditCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }

    public static IReadOnlyList<PositionDetail> FieldsFor(PositionValuation row, PortfolioSnapshot snapshot, CultureInfo culture)
    {
        var quote = snapshot.Market.ForSymbol(row.Symbol);
        var description = PortfolioPresentation.Quote(quote, culture);
        if (quote.Price is { } price)
            description += Environment.NewLine + price.RetrievedAtUtc.ToLocalTime().ToString("g", culture);

        return
        [
            Field("PositionSymbol", PortfolioPresentation.Symbol(row, culture)),
            Field("PositionQuantity", DecimalInput.Format(row.Quantity, culture)),
            Field("PositionQuote", Money(row.UnitPriceUsd)),
            Field("PositionAverage", Money(row.AveragePurchaseValue)),
            Field("PositionInvested", Money(row.AmountInvested)),
            Field("PositionValue", Money(row.CurrentValue)),
            Field("PositionProfit", Money(row.UnrealizedProfit), row.UnrealizedProfit),
            Field("PositionReturn", Percent(row.ReturnPercentage), row.ReturnPercentage),
            Field("PositionInvestedWeight", Percent(row.InvestedWeightPercentage)),
            Field("PositionAssetWeight", Percent(row.AssetWeightPercentage)),
            Field("PositionTarget", Money(row.TargetProfitPrice == 0m ? null : row.TargetProfitPrice)),
            Field("PositionQuoteState", description)
        ];

        string Money(decimal? value) => PortfolioPresentation.Money(value, culture);
        string Percent(decimal? value) => PortfolioPresentation.Percent(value, culture, compact: false);
        PositionDetail Field(string key, string value, decimal? direction = null) =>
            new(Resources.Localization.MobileText.Get(key, culture), value, direction is > 0m, direction is < 0m);
    }
}

internal sealed record PositionDetail(string Label, string Value, bool IsProfit, bool IsLoss);
