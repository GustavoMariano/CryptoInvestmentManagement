using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;

namespace CryptoInvestmentManagement.Tests.History;

internal sealed class HistoryFixture : IDisposable
{
    internal TemporaryWallet Wallet { get; } = new();
    internal TemporaryWallet Logs { get; } = new();
    internal MarketTestContext Network { get; } = new();
    internal HistoryTestClock Clock { get; } = new(new DateTimeOffset(2026, 11, 29, 2, 55, 0, TimeSpan.Zero));
    internal LocalSettingsStore Settings { get; }
    internal HistoryStore Store { get; }
    internal PortfolioHistoryService History { get; }

    internal HistoryFixture()
    {
        Wallet.Database.InitializeNew();
        Settings = new LocalSettingsStore(Wallet.PathFor("settings.json"));
        Store = new HistoryStore(Wallet.Database);
        History = NewService();
    }

    internal PortfolioHistoryService NewService() => new(new HistoryStore(Wallet.Database), Settings, Clock,
        new LocalDiagnosticLog(Path.GetDirectoryName(Logs.DatabasePath)!, Clock));

    internal PortfolioService Portfolio(MarketQuoteService? quotes = null, PortfolioHistoryService? history = null) =>
        new(Wallet.Service, quotes ?? Network.Service(_ => throw new InvalidOperationException("Unexpected HTTP."), out _), history ?? History);

    internal void Toggle(bool enabled) => Settings.Save(Settings.Load().Settings with { PortfolioHistoryEnabled = enabled });

    internal Coin Insert(string symbol, decimal quantity, decimal capital, decimal target = 0m)
    {
        var position = new Coin(0, symbol, quantity, capital, target);
        Wallet.Service.InsertCoin(position);
        return position;
    }

    internal DateTimeOffset Cache(string symbol, decimal price, string? pair = null)
    {
        var now = Network.Clock.GetUtcNow();
        Network.Cache.Save([new MarketPrice(symbol, pair ?? symbol + "USD", price, now, now)]);
        return now;
    }

    public void Dispose()
    {
        Network.Dispose();
        Logs.Dispose();
        Wallet.Dispose();
    }
}

internal sealed class HistoryTestClock(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;
    private TimeZoneInfo _timeZone = TimeZoneInfo.CreateCustomTimeZone(
        "CIM test UTC-03", TimeSpan.FromHours(-3), "CIM test UTC-03", "CIM test UTC-03");
    public override TimeZoneInfo LocalTimeZone => _timeZone;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    internal void Advance(TimeSpan difference) => Interlocked.Add(ref _ticks, difference.Ticks);
    internal void ChangeZone(TimeZoneInfo timeZone) => _timeZone = timeZone;
}
