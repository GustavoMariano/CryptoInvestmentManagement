using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.Export;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.UI.Feature.Coins;
using CryptoInvestmentManagement.UI.Shared;

namespace CryptoInvestmentManagement.UI;

public partial class MainForm : Form
{
    private readonly OperationCoins _operation;
    private readonly PortfolioService _portfolio;
    private readonly PortfolioExporter _exporter;
    private readonly LocalSettingsStore _settingsStore;
    private readonly LocalDiagnosticLog _diagnostics;
    private readonly System.Windows.Forms.Timer _autoRefresh;
    private readonly System.Windows.Forms.Timer _ageQuotes;
    private readonly ToolStripStatusLabel _marketStatus = new() { Name = "marketStatus", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripDropDownButton _autoMenu = new("Auto") { Name = "autoRefreshMenu" };

    private LocalSettings _settings;
    private string? _settingsNotice;
    private PortfolioSnapshot? _snapshot;
    private CancellationTokenSource? _refreshCancellation;
    private bool _refreshFailed;
    private bool _editing;
    private bool _queued;
    private bool _closing;
    private bool _exporting;
    private bool _closeAfterExport;

    public MainForm(CoinAppService coins, PortfolioService portfolio, PortfolioExporter exporter,
        LocalSettingsStore settingsStore, LocalDiagnosticLog diagnostics)
    {
        InitializeComponent();
        _operation = new OperationCoins(coins, this);
        _portfolio = portfolio;
        _exporter = exporter;
        _settingsStore = settingsStore;
        _diagnostics = diagnostics;
        _operation.Table.Dock = DockStyle.Fill;
        splitContainer.Panel2.Controls.Clear();
        splitContainer.Panel2.Controls.Add(_operation.Table);
        buttonExport.Enabled = false;

        var loaded = _settingsStore.Load();
        _settings = loaded.Settings;
        if (loaded.State is not (SettingsLoadState.Loaded or SettingsLoadState.Missing))
        {
            _settingsNotice = "Using default settings";
            _diagnostics.TryWrite(DiagnosticEvent.SettingsRead, loaded.Cause, reason: (int)loaded.State);
        }

        components ??= new System.ComponentModel.Container();
        _autoRefresh = new System.Windows.Forms.Timer(components);
        _autoRefresh.Tick += async (_, _) => await RefreshMarketAsync();
        _ageQuotes = new System.Windows.Forms.Timer(components) { Interval = 15_000 };
        _ageQuotes.Tick += (_, _) => ReassessQuotes();
        ConfigureMarketControls();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!LoadLocalPositions())
            return;

        ApplyAutoRefresh();
        _ageQuotes.Start();
        await RefreshMarketAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
            return;
        if (_exporting && e.CloseReason == CloseReason.UserClosing)
        {
            _closeAfterExport = true;
            e.Cancel = true;
            return;
        }

        _closing = true;
        _autoRefresh.Stop();
        _ageQuotes.Stop();
        _refreshCancellation?.Cancel();
    }

    private async void buttonAdd_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.AddCoin);
    private async void buttonRemove_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.DeleteCoin);
    private async void buttonUpdate_Click(object? sender, EventArgs e) => await ChangePositionsAsync(_operation.UpdateCoin);

    private async void buttonExport_Click(object? sender, EventArgs e)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export portfolio",
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
            FileName = "CIM Portfolio",
            AddExtension = true,
            CheckPathExists = true,
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await ExportAsync(dialog.FileName);
    }

    private async Task ExportAsync(string path)
    {
        if (_snapshot is not { } snapshot || _exporting || _closing)
            return;

        _exporting = true;
        buttonExport.Enabled = false;
        ShowMarketStatus();
        try
        {
            await Task.Run(() => _exporter.Export(path, _portfolio.Reassess(snapshot)));
            if (!_closing && !_closeAfterExport)
                MessageBox.Show(this, "Portfolio exported.", "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error)
        {
            if (!_closing)
                ErrorDialog.Show(this, "Portfolio export failed", error, _diagnostics, DiagnosticEvent.Export);
            else
                _diagnostics.TryWrite(DiagnosticEvent.Export, error);
        }
        finally
        {
            _exporting = false;
            if (!_closing)
            {
                buttonExport.Enabled = true;
                ShowMarketStatus();
                if (_closeAfterExport)
                    Close();
            }
        }
    }

    private async void buttonReload_Click(object? sender, EventArgs e)
    {
        if (LoadLocalPositions())
            await RefreshMarketAsync();
    }

    private async Task ChangePositionsAsync(Func<PositionChange> change)
    {
        if (_editing || _closing)
            return;

        _editing = true;
        try
        {
            var result = change();
            if (result == PositionChange.Unchanged)
                return;
            if (result == PositionChange.Missing)
                _diagnostics.TryWrite(DiagnosticEvent.PositionWrite, reason: (int)OperationError.MissingRecord);
            _refreshCancellation?.Cancel();
            if (!LoadLocalPositions() || result == PositionChange.Missing)
                return;
            _queued = true;
        }
        catch (Exception error)
        {
            if (!_closing)
                ErrorDialog.Show(this, "Position change failed", error, _diagnostics, DiagnosticEvent.PositionWrite);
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
            _snapshot = _portfolio.Load();
            _refreshFailed = false;
            LogMarketFailures(_snapshot.Market);
            buttonExport.Enabled = !_exporting;
            ShowSnapshot();
            return true;
        }
        catch (Exception error)
        {
            if (!_closing)
                ErrorDialog.Show(this, "Wallet read failed", error, _diagnostics, DiagnosticEvent.WalletRead);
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
                var result = await _portfolio.RefreshAsync(_snapshot, cancellation.Token);
                if (!cancellation.IsCancellationRequested && !_closing)
                {
                    if (_portfolio.IsCurrent(result))
                    {
                        _refreshFailed = false;
                        LogMarketFailures(result.Market);
                        _snapshot = result;
                    }
                    else
                    {
                        LoadLocalPositions();
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // An edit or closing the window superseded this refresh.
            }
            catch (PortfolioSnapshotOutdatedException)
            {
                if (!_closing && !_editing)
                    LoadLocalPositions();
            }
            catch (Exception error)
            {
                _diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, error);
                _refreshFailed = true;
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

    private void ReassessQuotes()
    {
        if (_editing || _closing || _snapshot is not { } before)
            return;

        try
        {
            _snapshot = _portfolio.Reassess(before);
            if (!ReferenceEquals(before, _snapshot))
                ShowSnapshot();
        }
        catch (PortfolioSnapshotOutdatedException)
        {
            _refreshCancellation?.Cancel();
            LoadLocalPositions();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
        }
    }

    private void LogMarketFailures(MarketSnapshot market)
    {
        foreach (var failure in market.Failures)
            _diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, failure.Cause, reason: (int)failure.Error,
                httpStatus: (int?)failure.Status);
    }

    private void ShowSnapshot()
    {
        if (_snapshot is not { } snapshot || _closing)
            return;

        var portfolio = snapshot.Summary;
        _operation.Table.UpdateGrid(portfolio, snapshot.Market);
        labelTotal.Text = $"Total Investment: {FormatUsd(portfolio.TotalInvested)}";
        labelCurrent.Text = $"Current Value: {FormatUsd(portfolio.CurrentValue)}";
        if (portfolio.ValuedPositionCount < portfolio.Positions.Count)
            labelCurrent.Text += $" ({portfolio.ValuedPositionCount}/{portfolio.Positions.Count} valued)";
        else if (snapshot.HasStalePrices)
            labelCurrent.Text += " (estimated)";

        labelTargetProfit.Text = $"Total Target Value: {FormatUsd(portfolio.TotalLegacyTarget)}";
        ShowMarketStatus();
    }

    private void ShowMarketStatus()
    {
        if (_snapshot is not { } snapshot)
            return;

        var market = snapshot.Market;
        var state = _refreshCancellation is not null ? "Updating prices…" : _refreshFailed ? "Update failed" : market.UpdateState switch
        {
            MarketUpdateState.Updated => "Quotes checked",
            MarketUpdateState.Partial => "Partial update",
            MarketUpdateState.Failed => "Update failed",
            _ => "Local wallet loaded"
        };

        var latest = market.Quotes.Values.Max(quote => quote.Price?.RetrievedAtUtc);
        if (latest.HasValue)
            state += $" · Last quote {latest.Value.LocalDateTime:g}";
        if (market.UpdateState == MarketUpdateState.Failed &&
            market.Failures.FirstOrDefault(failure => failure.Error != MarketError.CacheUnavailable) is { } failure)
            state += $" · {failure.Error}";
        if (market.Failures.Any(failure => failure.Error == MarketError.CacheUnavailable))
            state += " · Quote cache unavailable";
        if (_settingsNotice is not null)
            state += $" · {_settingsNotice}";
        if (_exporting)
            state += " · Exporting…";

        _marketStatus.Text = state + " · Binance";
    }

    private void ConfigureMarketControls()
    {
        var strip = new StatusStrip { Name = "marketStrip", SizingGrip = false };
        strip.Items.AddRange([_marketStatus, _autoMenu]);
        Controls.Add(strip);
        strip.BringToFront();

        _autoMenu.DropDownItems.Add("Off", null, (_, _) => ChangeAutoRefresh(settings => settings with { AutoRefreshEnabled = false }));
        foreach (var minutes in LocalSettings.RefreshIntervals)
            _autoMenu.DropDownItems.Add($"{minutes} min", null, (_, _) =>
                ChangeAutoRefresh(settings => settings with { AutoRefreshEnabled = true, AutoRefreshMinutes = minutes }));
        _autoMenu.Text = _settings.AutoRefreshEnabled ? $"Auto {_settings.AutoRefreshMinutes} min" : "Auto off";
    }

    private void ChangeAutoRefresh(Func<LocalSettings, LocalSettings> update)
    {
        _settings = update(_settings);
        try
        {
            _settings = _settingsStore.Update(update);
            _settingsNotice = null;
        }
        catch (Exception error)
        {
            _settingsNotice = "Settings not saved";
            _diagnostics.TryWrite(DiagnosticEvent.SettingsWrite, error, reason: (int)OperationFailure.FromException(error).Kind);
        }
        ApplyAutoRefresh();
        ShowMarketStatus();
    }

    private void ApplyAutoRefresh()
    {
        _autoRefresh.Stop();
        _autoMenu.Text = _settings.AutoRefreshEnabled ? $"Auto {_settings.AutoRefreshMinutes} min" : "Auto off";
        if (_settings.AutoRefreshEnabled)
        {
            _autoRefresh.Interval = _settings.AutoRefreshMinutes * 60_000;
            _autoRefresh.Start();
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
