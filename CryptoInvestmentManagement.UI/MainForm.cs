using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Feature.Coins;

namespace CryptoInvestmentManagement.UI;

public partial class MainForm : Form
{
    private readonly OperationCoins _operation;
    private CancellationTokenSource? _refreshCancellation;

    public MainForm(CoinAppService coinService)
    {
        InitializeComponent();
        _operation = new OperationCoins(coinService);
        _operation.Table.Dock = DockStyle.Fill;
        splitContainer.Panel2.Controls.Clear();
        splitContainer.Panel2.Controls.Add(_operation.Table);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await RefreshPortfolioAsync();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshCancellation?.Cancel();
        base.OnFormClosed(e);
    }

    private async void buttonAdd_Click(object? sender, EventArgs e) =>
        await RefreshPortfolioAsync(_operation.AddCoin);

    private async void buttonRemove_Click(object? sender, EventArgs e) =>
        await RefreshPortfolioAsync(_operation.DeleteCoin);

    private async void buttonUpdate_Click(object? sender, EventArgs e) =>
        await RefreshPortfolioAsync(_operation.UpdateCoin);

    private void buttonExport_Click(object? sender, EventArgs e)
    {
        var dataGridView = _operation.Table.Controls.OfType<DataGridView>().FirstOrDefault();
        if (dataGridView is not null)
            _operation.ExportToXLSX(dataGridView);
        else
            MessageBox.Show("The table could not be found for export.");
    }

    private async void buttonReload_Click(object? sender, EventArgs e) =>
        await RefreshPortfolioAsync();

    private async Task RefreshPortfolioAsync(Func<bool>? change = null)
    {
        if (_refreshCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _refreshCancellation = cancellation;
        SetPortfolioCommandsEnabled(false);
        try
        {
            if (change is not null && !change())
                return;

            var portfolio = await _operation.LoadPortfolioAsync(cancellation.Token);
            if (IsDisposed || Disposing)
                return;

            _operation.Table.UpdateGrid(portfolio.Positions.ToList());
            UpdateTotalLabels(portfolio);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Closing the window cancels the in-flight refresh.
        }
        catch (Exception exception)
        {
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this, exception.Message, "Unable to update portfolio", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _refreshCancellation = null;
            if (!IsDisposed && !Disposing)
                SetPortfolioCommandsEnabled(true);
        }
    }

    private void SetPortfolioCommandsEnabled(bool enabled)
    {
        buttonAdd.Enabled = enabled;
        buttonRemove.Enabled = enabled;
        buttonUpdate.Enabled = enabled;
        buttonReload.Enabled = enabled;
        buttonExport.Enabled = enabled;
    }

    private void UpdateTotalLabels(PortfolioSummary portfolio)
    {
        labelTotal.Text = $"Total Investment: {FormatUsd(portfolio.TotalInvested)}";
        labelCurrent.Text = $"Current Value: {FormatUsd(portfolio.CurrentValue)}";
        if (portfolio.ValuedPositionCount < portfolio.Positions.Count)
            labelCurrent.Text += $" ({portfolio.ValuedPositionCount}/{portfolio.Positions.Count} valued)";

        labelTargetProfit.Text = $"Total Target Profit: {FormatUsd(portfolio.TotalLegacyTarget)}";
    }

    private static string FormatUsd(decimal? amount)
    {
        if (amount is not decimal value)
            return "—";

        return Math.Abs(value) is > 0m and < 0.01m
            ? $"USD {DecimalInput.Format(value, CultureInfo.CurrentCulture)}"
            : $"USD {value:N2}";
    }
}
