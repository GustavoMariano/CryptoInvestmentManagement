using System.Diagnostics;
using System.Text.Json;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.ApiServices;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Features.Coins;
using OfficeOpenXml;

namespace CryptoInvestmentManagement.UI.Feature.Coins;

public class OperationCoins
{
    private readonly CoinAppService _coinsService;
    private readonly BinanceApiService _binance = new();
    private readonly CoinGeckoApiService _coinGecko = new();
    public TableCoinsControl Table { get; } = new();

    public OperationCoins(CoinAppService coinsService)
    {
        _coinsService = coinsService;
    }

    public bool AddCoin()
    {
        using var form = new AddCoin("Add Coin");
        return form.ShowDialog() == DialogResult.OK && form.Coin is { } coin &&
            _coinsService.InsertCoin(coin);
    }

    public bool UpdateCoin()
    {
        var id = Table.GetSelectedId();
        if (id == 0)
        {
            MessageBox.Show("Select a crypto to update", "Update Crypto", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return false;
        }

        var existing = _coinsService.GetCoinById(id);
        if (existing is null)
        {
            MessageBox.Show("The selected position no longer exists.", "Update Crypto");
            return true;
        }

        using var form = new AddCoin("Update Crypto", existing);
        if (form.ShowDialog() != DialogResult.OK || form.Coin is not { } coin)
            return false;

        if (!_coinsService.UpdateCoin(id, coin))
            MessageBox.Show("The selected position no longer exists.", "Update Crypto");

        return true;
    }

    public bool DeleteCoin()
    {
        var id = Table.GetSelectedId();
        if (id == 0)
        {
            MessageBox.Show("Select a crypto to remove", "Remove Crypto", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return false;
        }

        var existing = _coinsService.GetCoinById(id);
        if (existing is null)
        {
            MessageBox.Show("The selected position no longer exists.", "Remove Crypto");
            return true;
        }

        if (MessageBox.Show($"Are you sure you want to remove the crypto [{existing.Symbol}]?",
            "Remove Crypto", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return false;

        if (!_coinsService.DeleteCoin(id))
            MessageBox.Show("The selected position no longer exists.", "Remove Crypto");

        return true;
    }

    public async Task<PortfolioSummary> LoadPortfolioAsync(CancellationToken cancellationToken)
    {
        var positions = _coinsService.GetAllCoins();
        var symbols = positions.Select(coin => coin.Symbol?.Trim())
            .OfType<string>()
            .Where(symbol => symbol.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var prices = await GetUsdPricesAsync(symbols, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return PortfolioCalculator.Calculate(positions.Select(coin => (
            coin,
            prices.TryGetValue(coin.Symbol?.Trim() ?? "", out var price) ? (decimal?)price : null)));
    }

    private async Task<Dictionary<string, decimal>> GetUsdPricesAsync(string[] symbols, CancellationToken cancellationToken)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (symbols.Length == 0)
            return prices;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var pairs = await TryGetQuotesAsync(() => _binance.GetPairPricesAsync(budget.Token), [], cancellationToken);
        var needsTetherRate = symbols.Any(symbol => !pairs.ContainsKey(symbol + "USD") &&
            (symbol.Equals("USDT", StringComparison.OrdinalIgnoreCase) || pairs.ContainsKey(symbol + "USDT")));

        decimal? tetherUsd = pairs.TryGetValue("USDTUSD", out var rate) ? rate : null;
        if (tetherUsd is null && needsTetherRate && !budget.IsCancellationRequested)
            tetherUsd = await TryGetQuotesAsync(() => _coinGecko.GetTetherUsdPriceAsync(budget.Token), null, cancellationToken);

        foreach (var symbol in symbols)
        {
            if (pairs.TryGetValue(symbol + "USD", out var directPrice))
                prices.Add(symbol, directPrice);
            else if (symbol.Equals("USDT", StringComparison.OrdinalIgnoreCase) && tetherUsd is decimal tetherPrice)
                prices.Add(symbol, tetherPrice);
            else if (pairs.TryGetValue(symbol + "USDT", out var usdtPrice) &&
                     UsdQuote.FromUsdt(usdtPrice, tetherUsd) is decimal convertedPrice)
                prices.Add(symbol, convertedPrice);
        }

        var missing = symbols.Where(symbol => !prices.ContainsKey(symbol))
            .Chunk(CoinGeckoApiService.MaxSymbolsPerRequest);
        foreach (var batch in missing)
        {
            if (budget.IsCancellationRequested)
                break;

            var fallback = await TryGetQuotesAsync(
                () => _coinGecko.GetUsdPricesBySymbolAsync(batch, budget.Token), [], cancellationToken);
            foreach (var symbol in batch)
            {
                if (fallback.TryGetValue(symbol, out var price))
                    prices.TryAdd(symbol, price);
            }
        }

        return prices;
    }

    private static async Task<T> TryGetQuotesAsync<T>(
        Func<Task<T>> request, T unavailable, CancellationToken cancellationToken)
    {
        try
        {
            return await request();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Trace.TraceWarning("Quote request failed: {0}", exception.GetType().Name);
            return unavailable;
        }
    }

    public void ExportToXLSX(DataGridView dataGridView)
    {
        try
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            var filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"Crypto Investment Management.xlsx");

            using (var package = new ExcelPackage(new FileInfo(filePath)))
            {
                var workSheet = package.Workbook.Worksheets.Add($"CIM {DateTime.Now.ToString("dd-MM-yyyy")}.xlsx");

                for (int col = 0; col < dataGridView.Columns.Count; col++)
                {
                    workSheet.Cells[1, col + 1].Value = dataGridView.Columns[col].HeaderText;
                    workSheet.Cells[1, col + 1].Style.Font.Bold = true;
                }

                for (int row = 0; row < dataGridView.Rows.Count; row++)
                {
                    for (int col = 0; col < dataGridView.Columns.Count; col++)
                    {
                        var cellValue = dataGridView.Rows[row].Cells[col].Value?.ToString();

                        workSheet.Cells[row + 2, col + 1].Value = cellValue;

                        if (dataGridView.Columns[col].DefaultCellStyle.Format == "$ ###,###.00")
                            workSheet.Cells[row + 2, col + 1].Style.Numberformat.Format = "$ ###,###.00";

                        if (dataGridView.Columns[col].DataPropertyName == nameof(PositionValuation.UnrealizedProfit))
                        {
                            if (dataGridView.Rows[row].Cells[col].Value is decimal profitValue)
                            {
                                if (profitValue > 0)
                                {
                                    workSheet.Cells[row + 2, col + 1].Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                                    workSheet.Cells[row + 2, col + 1].Style.Fill.BackgroundColor.SetColor(Color.LightGreen);
                                }
                                else if (profitValue < 0)
                                {
                                    workSheet.Cells[row + 2, col + 1].Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                                    workSheet.Cells[row + 2, col + 1].Style.Fill.BackgroundColor.SetColor(Color.LightCoral);
                                }
                            }
                        }
                    }
                }
                package.Save();
            }

            MessageBox.Show("Export completed successfully!", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Error exporting to Excel: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
