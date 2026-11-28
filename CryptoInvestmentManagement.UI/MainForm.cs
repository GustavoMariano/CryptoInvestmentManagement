using System.Globalization;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.UI.Feature.Coins;

namespace CryptoInvestmentManagement.UI;

public partial class MainForm : Form
{
    private readonly OperationCoins _operation;
    private readonly MarketQuoteService _market;
    private readonly System.Windows.Forms.Timer _autoRefresh;
    private readonly System.Windows.Forms.Timer _ageQuotes;
    private readonly ToolStripStatusLabel _marketStatus = new() { Name = "marketStatus", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripDropDownButton _autoMenu = new("Auto") { Name = "autoRefreshMenu" };

    private IReadOnlyList<Coin> _positions = [];
    private MarketSnapshot? _snapshot;
    private CancellationTokenSource? _refreshCancellation;
    private bool _editing;
    private bool _queued;
    private bool _closing;

    public MainForm(CoinAppService coinService, MarketQuoteService market)
    {
        InitializeComponent();
        _operation = new OperationCoins(coinService);
        _market = market;
        _operation.Table.Dock = DockStyle.Fill;
        splitContainer.Panel2.Controls.Clear();
        splitContainer.Panel2.Controls.Add(_operation.Table);

        components ??= new System.ComponentModel.Container();
        _autoRefresh = new System.Windows.Forms.Timer(components);
        _autoRefresh.Tick += async (_, _) => await RefreshMarketAsync();
        _ageQuotes = new System.Windows.Forms.Timer(components) { Interval = 15_000 };
        _ageQuotes.Tick += (_, _) =>
        {
            if (_editing || _snapshot is not { } before)
                return;
            _snapshot = _market.Reassess(before);
            if (!ReferenceEquals(before, _snapshot))
                ShowSnapshot();
        };
        ConfigureMarketControls();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!LoadLocalPositions())
            return;

        _autoRefresh.Start();
        _ageQuotes.Start();
        await RefreshMarketAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
            return;

        _closing = true;
        _autoRefresh.Stop();
        _ageQuotes.Stop();
        _refreshCancellation?.Cancel();
    }

    private async void buttonAdd_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.AddCoin);
    private async void buttonRemove_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.DeleteCoin);
    private async void buttonUpdate_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.UpdateCoin);

    private void buttonExport_Click(object? sender, EventArgs e)
    {
        if (_operation.Table.Controls.OfType<DataGridView>().FirstOrDefault() is { } grid)
            _operation.ExportToXLSX(grid);
    }

    private async void buttonReload_Click(object? sender, EventArgs e)
    {
        if (LoadLocalPositions())
            await RefreshMarketAsync();
    }

    private async Task ChangePositionsAsync(Func<bool> change)
    {
        if (_editing || _closing)
            return;

        _editing = true;
        try
        {
            if (!change() || !LoadLocalPositions())
                return;

            _queued = true;
            _refreshCancellation?.Cancel();
        }
        catch (Exception error)
        {
            ShowWalletError(error);
            return;
        }
        finally
        {
            _editing = false;
            if (_refreshCancellation is null)
                ShowSnapshot();
        }

        await RefreshMarketAsync();
    }

    private bool LoadLocalPositions()
    {
        try
        {
            _positions = _operation.GetPositions();
            _snapshot = _market.ReadCached(PositionSymbols());
            ShowSnapshot();
            return true;
        }
        catch (Exception error)
        {
            ShowWalletError(error);
            return false;
        }
    }

    private async Task RefreshMarketAsync()
    {
        if (_editing || _closing || _refreshCancellation is not null || _snapshot is null)
            return;

        do
        {
            _queued = false;
            using var cancellation = new CancellationTokenSource();
            _refreshCancellation = cancellation;
            buttonReload.Enabled = false;
            ShowMarketStatus();
            try
            {
                var result = await _market.RefreshAsync(PositionSymbols(), cancellation.Token);
                if (!cancellation.IsCancellationRequested && !_closing)
                    _snapshot = result;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!_closing)
                    _snapshot = _snapshot with
                    {
                        UpdateState = MarketUpdateState.Failed,
                        Failures = [new MarketFailure(MarketError.InvalidResponse, Cause: error)]
                    };
            }
            finally
            {
                _refreshCancellation = null;
                if (!_closing)
                {
                    buttonReload.Enabled = true;
                    if (!_editing)
                        ShowSnapshot();
                }
            }
        } while (_queued && !_closing && !_editing);
    }

    private IEnumerable<string?> PositionSymbols() => _positions.Select(position => position.Symbol);

    private void ShowSnapshot()
    {
        if (_snapshot is null || _closing)
            return;

        var portfolio = PortfolioCalculator.Calculate(_positions.Select(position =>
            (position, _snapshot.ForSymbol(position.Symbol).Price?.Price)));
        _operation.Table.UpdateGrid(portfolio, _snapshot);

        labelTotal.Text = $"Total Investment: {FormatUsd(portfolio.TotalInvested)}";
        labelCurrent.Text = $"Current Value: {FormatUsd(portfolio.CurrentValue)}";
        if (portfolio.ValuedPositionCount < portfolio.Positions.Count)
            labelCurrent.Text += $" ({portfolio.ValuedPositionCount}/{portfolio.Positions.Count} valued)";
        else if (_snapshot.Quotes.Values.Any(quote => quote.Availability == QuoteAvailability.Stale))
            labelCurrent.Text += " (estimated)";

        labelTargetProfit.Text = $"Total Target Profit: {FormatUsd(portfolio.TotalLegacyTarget)}";
        ShowMarketStatus();
    }

    private void ShowMarketStatus()
    {
        if (_snapshot is not { } snapshot)
            return;

        var state = _refreshCancellation is not null ? "Updating prices…" : snapshot.UpdateState switch
        {
            MarketUpdateState.Updated => "Quotes checked",
            MarketUpdateState.Partial => "Partial update",
            MarketUpdateState.Failed => "Update failed",
            _ => "Local wallet loaded"
        };

        var visiblePrices = snapshot.Quotes.Values.Select(quote => quote.Price).OfType<MarketPrice>().ToArray();
        if (visiblePrices.Length > 0)
            state += $" · Last quote {visiblePrices.Max(price => price.RetrievedAtUtc).LocalDateTime:g}";
        if (snapshot.UpdateState == MarketUpdateState.Failed &&
            snapshot.Failures.FirstOrDefault(failure => failure.Error != MarketError.CacheUnavailable) is { } failure)
            state += $" · {failure.Error}";
        if (snapshot.Failures.Any(failure => failure.Error == MarketError.CacheUnavailable))
            state += " · Quote cache unavailable";

        _marketStatus.Text = state + " · Binance";
    }

    private void ConfigureMarketControls()
    {
        var strip = new StatusStrip { Name = "marketStrip", SizingGrip = false };
        strip.Items.AddRange([_marketStatus, _autoMenu]);
        Controls.Add(strip);
        strip.BringToFront();

        _autoMenu.DropDownItems.Add("Off", null, (_, _) => SetAutoInterval(null));
        var defaultInterval = _market.Options.RefreshInterval;
        _autoMenu.DropDownItems.Add("Default", null, (_, _) => SetAutoInterval(defaultInterval));
        _autoMenu.DropDownItems.Add("15 min", null, (_, _) => SetAutoInterval(TimeSpan.FromMinutes(15)));
        _autoMenu.DropDownItems.Add("30 min", null, (_, _) => SetAutoInterval(TimeSpan.FromMinutes(30)));
        SetAutoInterval(defaultInterval);
        _autoRefresh.Stop();
    }

    private void SetAutoInterval(TimeSpan? interval)
    {
        _autoRefresh.Stop();
        _autoMenu.Text = interval is { } delay ? $"Auto {delay.TotalMinutes:0.##} min" : "Auto off";
        if (interval is { } enabled)
        {
            _autoRefresh.Interval = (int)Math.Clamp(enabled.TotalMilliseconds, 1, int.MaxValue);
            _autoRefresh.Start();
        }
    }

    private void ShowWalletError(Exception error)
    {
        if (!_closing)
        {
            var detail = error is ArgumentException ? error.Message : "Check that the local wallet is accessible.";
            MessageBox.Show(this, detail, "Wallet operation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string FormatUsd(decimal? amount)
    {
        if (amount is not decimal value)
            return "—";

        var formatted = Math.Abs(value) is > 0m and < 0.01m
            ? DecimalInput.Format(value, CultureInfo.CurrentCulture)
            : value.ToString("N2", CultureInfo.CurrentCulture);
        return $"USD {formatted}";
    }
}
