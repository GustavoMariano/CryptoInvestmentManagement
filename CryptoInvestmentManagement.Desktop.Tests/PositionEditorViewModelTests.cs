using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.MarketData;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class PositionEditorViewModelTests
{
    [Fact]
    public void EditingAnImportedUnknownCostAllowsLeavingItBlankOrSupplyingCapital()
    {
        var original = new Coin(7, "ASSET", 4m, null, 0m);
        var blank = NewEditor(original);
        blank.SaveCommand.Execute(null);
        Assert.Null(Assert.IsType<Coin>(blank.Result).AmountInvested);

        var corrected = NewEditor(original);
        corrected.InvestedText = "12";
        corrected.SaveCommand.Execute(null);
        var saved = Assert.IsType<Coin>(corrected.Result);
        Assert.Equal(original.Id, saved.Id);
        Assert.Equal(12m, saved.AmountInvested);
        Assert.Equal(3m, saved.AveragePurchaseValue);
    }
    [Theory]
    [InlineData(PositionEntryMode.CalculateAverage)]
    [InlineData(PositionEntryMode.CalculateInvested)]
    [InlineData(PositionEntryMode.CalculateQuantity)]
    public void CalculatesTheSelectedFieldAndProducesAnUnpersistedPosition(PositionEntryMode mode)
    {
        var model = NewEditor();
        model.Mode = mode;
        model.SymbolText = " btc ";

        if (!model.IsQuantityCalculated)
            model.QuantityText = "4";
        if (!model.IsInvestedCalculated)
            model.InvestedText = "9";
        if (!model.IsAverageCalculated)
            model.AverageText = "2.25";

        Assert.Equal("4", model.QuantityText);
        Assert.Equal("9", model.InvestedText);
        Assert.Equal("2.25", model.AverageText);
        Assert.True(model.SaveCommand.CanExecute(null));
        Assert.Null(model.Result);

        model.SaveCommand.Execute(null);

        var result = Assert.IsType<Coin>(model.Result);
        Assert.Equal(0, result.Id);
        Assert.Equal("BTC", result.Symbol);
        Assert.Equal(4m, result.Quantity);
        Assert.Equal(9m, result.AmountInvested);
        Assert.Equal(2.25m, result.AveragePurchaseValue);
        Assert.Equal(0m, result.TargetProfitPrice);
    }

    [Fact]
    public void LocalizedInputKeepsTheSmallestDecimalQuantityAndPrices()
    {
        var localization = new LocalizationSource();
        localization.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        var model = new PositionEditorViewModel(localization, _ => QuoteStatus.Unavailable);
        model.SymbolText = " btc ";
        model.QuantityText = "0.0000000000000000000000000001";
        model.InvestedText = "0,0000000000000000000000000002";
        model.TargetText = "7922816251426433759354395033,5";

        Assert.Equal("2", model.AverageText);
        model.SaveCommand.Execute(null);

        var result = Assert.IsType<Coin>(model.Result);
        Assert.Equal(0.0000000000000000000000000001m, result.Quantity);
        Assert.Equal(0.0000000000000000000000000002m, result.AmountInvested);
        Assert.Equal(7922816251426433759354395033.5m, result.TargetProfitPrice);
    }

    [Fact]
    public void SwitchingAllModesKeepsOriginalCapitalAndQuantityWithRecurringAverage()
    {
        var original = new Coin(42, " btc ", 3m, 1m, -4.2m);
        var model = NewEditor(original);
        Assert.Equal("0.3333333333333333333333333333", model.AverageText);

        foreach (var mode in new[] { PositionEntryMode.CalculateInvested, PositionEntryMode.CalculateQuantity, PositionEntryMode.CalculateAverage })
        {
            model.Mode = mode;
            Assert.Equal("3", model.QuantityText);
            Assert.Equal("1", model.InvestedText);
            Assert.Equal("-4.2", model.TargetText);
        }

        model.SaveCommand.Execute(null);
        var result = Assert.IsType<Coin>(model.Result);
        Assert.NotSame(original, result);
        Assert.Equal(original.Id, result.Id);
        Assert.Equal(original.Symbol, result.Symbol);
        Assert.Equal(original.Quantity, result.Quantity);
        Assert.Equal(original.AmountInvested, result.AmountInvested);
        Assert.Equal(original.TargetProfitPrice, result.TargetProfitPrice);
    }

    [Fact]
    public void UnacceptedChangesLeavePersistedInputsUntouched()
    {
        var original = new Coin(6, "legacy asset", 0.1234567890123456789012345678m, 1.21m, -1m);
        var model = NewEditor(original);
        Assert.True(model.CanSave);

        model.SymbolText = "ETH";
        model.QuantityText = "6";
        model.InvestedText = "7800";
        model.TargetText = "9000";

        Assert.True(model.CanSave);
        Assert.Null(model.Result);
        Assert.Equal("legacy asset", original.Symbol);
        Assert.Equal(0.1234567890123456789012345678m, original.Quantity);
        Assert.Equal(1.21m, original.AmountInvested);
        Assert.Equal(-1m, original.TargetProfitPrice);
    }

    [Theory]
    [InlineData("BAD SYMBOL", "1", "2", "3", nameof(PositionEditorViewModel.SymbolError))]
    [InlineData("BTC", "0", "2", "3", nameof(PositionEditorViewModel.QuantityError))]
    [InlineData("BTC", "-2", "2", "3", nameof(PositionEditorViewModel.QuantityError))]
    [InlineData("BTC", "0.12345678901234567890123456789", "2", "3", nameof(PositionEditorViewModel.QuantityError))]
    [InlineData("BTC", "1", "1,00.10", "3", nameof(PositionEditorViewModel.InvestedError))]
    [InlineData("BTC", "1", "2", "-3", nameof(PositionEditorViewModel.TargetError))]
    public void InvalidFieldsShowAnErrorAndBlockAcceptance(string symbol, string quantity, string invested, string target,
        string errorProperty)
    {
        var model = NewEditor();
        model.SymbolText = symbol;
        model.QuantityText = quantity;
        model.InvestedText = invested;
        model.TargetText = target;

        var message = Assert.IsType<string>(model.GetType().GetProperty(errorProperty)!.GetValue(model));
        Assert.DoesNotContain("[PositionEditor", message);
        Assert.False(model.SaveCommand.CanExecute(null));
        model.SaveCommand.Execute(null);
        Assert.Null(model.Result);
    }

    [Theory]
    [InlineData("79228162514264337593543950335", "2")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    public void UnrepresentableCalculatedCapitalNeverBecomesAZeroOrAcceptedValue(string quantity, string average)
    {
        var localization = new LocalizationSource();
        var model = new PositionEditorViewModel(localization, _ => QuoteStatus.Unavailable);
        model.Mode = PositionEntryMode.CalculateInvested;
        model.SymbolText = "BTC";
        model.QuantityText = quantity;
        model.AverageText = average;

        Assert.Empty(model.InvestedText);
        Assert.Equal(localization["PositionEditorPrecision"], model.InvestedError);
        Assert.False(model.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void AQuoteIsAppliedOnlyByTheUserAndOnlyWhenAverageIsEditable()
    {
        var symbols = new List<string?>();
        var time = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var quote = new QuoteStatus(new MarketPrice("BTC", "BTCUSD", 3.25m, time, time), QuoteAvailability.Cached);
        var model = new PositionEditorViewModel(new LocalizationSource(), symbol =>
        {
            symbols.Add(symbol);
            return quote;
        });
        model.SymbolText = " btc ";
        model.QuantityText = "2";
        model.InvestedText = "12";
        Assert.Equal(new[] { "BTC" }, symbols);
        Assert.Equal("$3.25", model.QuoteValue);
        Assert.Equal("6", model.AverageText);
        Assert.False(model.UseQuoteCommand.CanExecute(null));

        model.Mode = PositionEntryMode.CalculateInvested;
        Assert.Equal("6", model.AverageText);
        Assert.True(model.UseQuoteCommand.CanExecute(null));
        model.UseQuoteCommand.Execute(null);
        Assert.Equal("3.25", model.AverageText);
        Assert.Equal("6.5", model.InvestedText);
        Assert.Single(symbols);
    }

    [Fact]
    public void AnAmbiguousQuoteCannotPopulateAverageEvenIfItRetainsAnOlderPrice()
    {
        var time = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var quote = new QuoteStatus(new MarketPrice("DUP", "DUPUSD", 1m, time, time), QuoteAvailability.Stale, MarketError.Ambiguous);
        var localization = new LocalizationSource();
        var model = new PositionEditorViewModel(localization, _ => quote);
        model.SymbolText = "DUP";
        model.Mode = PositionEntryMode.CalculateInvested;
        model.QuantityText = "1";
        model.AverageText = "2";

        Assert.False(model.UseQuoteCommand.CanExecute(null));
        Assert.Equal(localization["UnavailableValue"], model.QuoteValue);
        Assert.Equal(localization["PositionEditorQuoteAmbiguous"], model.QuoteDetails);
        Assert.Equal("2", model.AverageText);
        Assert.True(model.CanSave);
    }

    [Fact]
    public void OfflineSaveAndEditUseExistingLegacyTargetSynchronization()
    {
        using var data = new TemporaryFolder();
        var wallet = new WalletDatabase(Path.Combine(data.Path, "synthetic.db"));
        wallet.InitializeNew();
        var positions = new CoinAppService(new CoinORM(wallet));
        var goals = new GoalStore(wallet);
        var add = NewEditor();
        add.SymbolText = "TEST";
        add.QuantityText = "3";
        add.InvestedText = "6";
        add.TargetText = "9.125";
        add.SaveCommand.Execute(null);
        var inserted = Assert.IsType<Coin>(add.Result);
        Assert.True(positions.InsertCoin(inserted));

        var linked = Assert.Single(goals.GetAll());
        Assert.True(linked.IsLegacy);
        Assert.Equal(GoalType.PositionValue, linked.Definition.Type);
        Assert.Equal(9.125m, linked.Definition.Desired);

        var editing = NewEditor(positions.GetCoinById(inserted.Id));
        editing.TargetText = "11.625";
        editing.SaveCommand.Execute(null);
        var changed = Assert.IsType<Coin>(editing.Result);
        Assert.True(positions.UpdateCoin(changed.Id, changed));

        var synchronized = Assert.Single(goals.GetAll());
        Assert.Equal(linked.Id, synchronized.Id);
        Assert.Equal(11.625m, synchronized.Definition.Desired);
        Assert.Equal(11.625m, positions.GetCoinById(inserted.Id)?.TargetProfitPrice);
    }

    private static PositionEditorViewModel NewEditor(Coin? existing = null) =>
        new(new LocalizationSource(), _ => QuoteStatus.Unavailable, existing);
}
