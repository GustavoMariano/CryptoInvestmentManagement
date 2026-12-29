using System.Net;
using System.Net.Http;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Infra.Settings;
using Xunit;

namespace CryptoInvestmentManagement.Desktop.Tests;

public sealed class SimulatorsPageTests
{
    [Fact]
    public void EditingAReplacedFieldDoesNotClearTheCurrentCalculation()
    {
        var model = new SimulatorsViewModel(new LocalizationSource(), () => null) { Tool = SimulatorTool.FutureValue };
        var detached = model.Fields.Single(field => field.Key == "SimFuturePrice");
        model.Tool = SimulatorTool.BreakEven;
        model.Tool = SimulatorTool.FutureValue;
        Set(model, "SimQuantity", "2");
        Set(model, "SimInvested", "100");
        Set(model, "SimFuturePrice", "75");
        model.CalculateCommand.Execute(null);
        var result = Assert.Single(model.Results, entry => entry.IsPrimary);
        detached.Input = "80";
        Assert.Same(result, Assert.Single(model.Results, entry => entry.IsPrimary));
    }

    [Fact]
    public void CultureChangesKeepInvalidInputInvalidUntilEditedAndClearPriorResults()
    {
        var texts = new LocalizationSource();
        var model = new SimulatorsViewModel(texts, () => null) { Tool = SimulatorTool.FutureValue };
        Set(model, "SimQuantity", "1,2.5");
        Set(model, "SimInvested", "100");
        Set(model, "SimFuturePrice", "120");
        texts.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        model.Relocalize();

        model.CalculateCommand.Execute(null);
        Assert.Equal(SimulationStatus.InvalidInput, model.Status);
        Assert.Equal("1,2.5", model.Fields.Single(field => field.Key == "SimQuantity").Input);
        Set(model, "SimQuantity", "1,250");
        model.CalculateCommand.Execute(null);
        var primary = Assert.Single(model.Results, result => result.IsPrimary);
        Assert.Same(model.Results[0], primary);
        Assert.Equal(texts["SimProjectedValue"], primary.Label);
        Assert.Equal(150m, primary.Value);
        Set(model, "SimQuantity", "1,25");
        Assert.Same(primary, model.Results[0]);
        Set(model, "SimFuturePrice", "125");
        Assert.Empty(model.Results);
        Assert.Null(model.Outcome);
    }

    [Theory]
    [InlineData("pt-BR", "0.0123", "123,45")]
    [InlineData("en-US", "0,0123", "123.45")]
    public void CalculationReadsRawTextWithoutWaitingForNormalization(string locale, string quantity, string futureQuote)
    {
        var texts = new LocalizationSource();
        texts.SetLanguage(locale);
        var model = new SimulatorsViewModel(texts, () => null) { Tool = SimulatorTool.FutureValue };
        Set(model, "SimQuantity", quantity);
        Set(model, "SimInvested", "0,50");
        Set(model, "SimFuturePrice", futureQuote);
        model.CalculateCommand.Execute(null);

        Assert.Equal(SimulationStatus.Valid, model.Status);
        Assert.Equal(1.518435m, Assert.Single(model.Results, value => value.IsPrimary).Value);
    }

    [Theory]
    [InlineData(SimulatorTool.Contribution, "SimNewAverage", 45)]
    [InlineData(SimulatorTool.TargetAverage, "SimContributionRequired", 80)]
    [InlineData(SimulatorTool.FutureValue, "SimProjectedValue", 150)]
    [InlineData(SimulatorTool.ProfitTarget, "SimRequiredQuote", 65)]
    [InlineData(SimulatorTool.PartialSale, "SimProceeds", 75)]
    [InlineData(SimulatorTool.BreakEven, "SimBreakEvenPrice", 50)]
    public void ManualInputUsesTheExistingPositionCalculators(SimulatorTool tool, string result, int expected)
    {
        var texts = new LocalizationSource();
        var model = new SimulatorsViewModel(texts, () => null) { Tool = tool };
        var values = new Dictionary<string, string>
        {
            ["SimQuantity"] = "2", ["SimInvested"] = "100", ["SimPurchasePrice"] = "40", ["SimContribution"] = "80",
            ["SimDesiredAverage"] = "45", ["SimFuturePrice"] = "75", ["SimReference"] = "60", ["SimDesiredProfit"] = "30",
            ["SimSalePrice"] = "75", ["SimSoldQuantity"] = "1"
        };
        foreach (var field in model.Fields)
            field.Input = values[field.Key];
        model.CalculateCommand.Execute(null);

        Assert.Equal(SimulationStatus.Valid, model.Status);
        Assert.Equal((decimal)expected, Assert.Single(model.Results, row => row.Label == texts[result]).Value);
        model.ResetCommand.Execute(null);
        Assert.Empty(model.Results);
    }

    [Fact]
    public void FormDistinguishesInvalidImpossibleAndLocalizedExactInput()
    {
        var texts = new LocalizationSource();
        var model = new SimulatorsViewModel(texts, () => null) { Tool = SimulatorTool.TargetAverage };
        Set(model, "SimQuantity", "2");
        Set(model, "SimInvested", "100");
        Set(model, "SimPurchasePrice", "80");
        Set(model, "SimDesiredAverage", "not-a-value");
        model.CalculateCommand.Execute(null);
        Assert.Equal(SimulationStatus.InvalidInput, model.Status);
        Assert.Contains(texts["SimDesiredAverage"], model.StatusText);
        Set(model, "SimDesiredAverage", "40.5");
        texts.SetLanguage(LocalSettings.BrazilianPortugueseLanguage);
        model.Relocalize();
        Assert.Equal("40,5", model.Fields.Single(field => field.Key == "SimDesiredAverage").Input);
        model.CalculateCommand.Execute(null);
        Assert.Equal(SimulationStatus.Impossible, model.Status);
        Assert.Empty(model.Results);
    }

    [Fact]
    public void ProjectionRetainsRepeatedPositionsAndPricesUnresolvedRowsSeparately()
    {
        using var root = new TemporaryFolder();
        using var services = new DesktopServices(root.Path, new Offline());
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "BTC", 1m, 30m, 0m));
        services.Coins.InsertCoin(new Coin(0, "BTC", 2m, 75m, 0m));
        services.Coins.InsertCoin(new Coin(0, "UNKNOWN", 2m, 80m, 0m));
        var now = DateTimeOffset.UtcNow;
        services.Cache.Save([new MarketPrice("BTC", "BTCUSD", 60m, now, now)]);
        var snapshot = services.Portfolio.Load();

        var model = new SimulatorsViewModel(new LocalizationSource(), () => snapshot) { Tool = SimulatorTool.Projection };
        Set(model, "SimChange", "10");
        model.CalculateCommand.Execute(null);
        var partial = Assert.IsType<PortfolioProjectionOutcome>(model.Outcome);
        Assert.Equal(ScenarioCoverage.Partial, partial.Projected.Coverage);
        Assert.Null(partial.Projected.ValueUsd);
        Assert.Equal(198m, partial.Projected.ValuedSubtotalUsd);

        model.Alternative = SimulationAlternative.PerAsset;
        Assert.Equal(2, model.Fields.Count);
        foreach (var input in model.Fields)
            input.Input = input.Asset is null ? "0" : "70";
        model.CalculateCommand.Execute(null);
        var complete = Assert.IsType<PortfolioProjectionOutcome>(model.Outcome);
        Assert.Equal(ScenarioCoverage.Complete, complete.Projected.Coverage);
        Assert.Equal(210m, complete.Projected.ValueUsd);
        Assert.Equal(3, model.Projection.Count);
        Assert.Equal(3, services.Coins.GetAllCoins().Count);

        model.Tool = SimulatorTool.FutureValue;
        model.RefreshPositions();
        Assert.Equal(2, model.Positions.Count(position => position.Symbol == "BTC"));
        model.Position = model.Positions.Last(position => position.Symbol == "BTC");
        Assert.Equal("", model.Fields.Single(field => field.Key == "SimReference").Input);
        model.UseQuoteCommand.Execute(null);
        Assert.Equal("60", model.Fields.Single(field => field.Key == "SimReference").Input);
    }

    private static void Set(SimulatorsViewModel model, string key, string value) =>
        model.Fields.Single(field => field.Key == key).Input = value;

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
