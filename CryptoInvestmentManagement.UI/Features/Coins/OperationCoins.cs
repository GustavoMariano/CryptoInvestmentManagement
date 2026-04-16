using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.CryptoBinanceApi;
using CryptoInvestmentManagement.Services.ApiServices;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Features.Coins;
using OfficeOpenXml;

namespace CryptoInvestmentManagement.UI.Feature.Coins;

public class OperationCoins
{
    private readonly CoinAppService _coinsService;
    private readonly TableCoinsControl tableCoins;
    public decimal totalAmountInvested = 0;
    public decimal totalCurrentValue = 0;
    public decimal totalTargetProfit = 0;

    public OperationCoins(CoinAppService coinsService)
    {
        _coinsService = coinsService;
        tableCoins = new TableCoinsControl();
    }

    public void AddCoin()
    {
        AddCoin form = new("Add Coin");
        if (form.ShowDialog() == DialogResult.OK)
        {
            _coinsService.InsertCoin(form.Coin);
            LoadGrid();
        }
    }

    public void UpdateCoin()
    {
        int id = tableCoins.GetSelectedId();
        if (id == 0)
        {
            MessageBox.Show("Select a crypto to update", "Update Crypto", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return;
        }

        AddCoin form = new("Update Crypto")
        {
            Coin = _coinsService.GetCoinById(id)
        };

        if (form.ShowDialog() == DialogResult.OK)
        {
            _coinsService.UpdateCoin(id, form.Coin);
            LoadGrid();
        }
    }

    public void DeleteCoin()
    {
        int id = tableCoins.GetSelectedId();
        if (id == 0)
        {
            MessageBox.Show("Select a crypto to remove", "Remove Crypto", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return;
        }

        if (MessageBox.Show($"Are you sure you want to remove the crypto [{_coinsService.GetCoinById(id).Symbol}]?",
            "Remove Crypto", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
        {
            _coinsService.DeleteCoin(id);
            LoadGrid();
        }
    }

    public UserControl GetTable()
    {
        LoadGrid();
        return tableCoins;
    }

    private async void LoadGrid()
    {
        List<Coin> coins = _coinsService.GetAllCoins();
        await CalculateCryptoStatistics(coins);
        tableCoins.UpdateGrid(coins);
    }

    private async Task CalculateCryptoStatistics(List<Coin> coins)
    {
        BinanceApiService binanceApiService = new ();
        var binanceCoins = await binanceApiService.GetCryptoPricesAsync();

        if (coins.Count > 0)
        {
            totalAmountInvested = coins.Sum(coin => coin.AmountInvested);
            totalCurrentValue = totalAmountInvested + coins.Sum(coin => coin.ProfitValue);
            totalTargetProfit = coins.Sum(coin => coin.TargetProfitPrice);
        }

        foreach (Coin coin in coins)
        {
            var binanceCoin = binanceCoins.FirstOrDefault(c => c.Symbol.Equals(
                $"{coin.Symbol}{(coin.Symbol.Equals("USDT", StringComparison.OrdinalIgnoreCase) ? "USD" : "USDT")}",
                StringComparison.OrdinalIgnoreCase));

            if (binanceCoin != null)
                coin.CurrentValueUsd = Convert.ToDecimal(binanceCoin.Price);
            else
            {
                CoinGeckoApiService coinGeckoApiService = new();
                coin.CurrentValueUsd = await coinGeckoApiService.GetCryptoPriceAsync(coin.Symbol);
            }

            coin.ProfitValue = (coin.CurrentValueUsd * (decimal)coin.Quantity) - (coin.AveragePurchaseValue * (decimal)coin.Quantity);
            coin.ProfitPercentage = Math.Round(((coin.ProfitValue + coin.AmountInvested) * 100) / coin.AmountInvested, 2);
            coin.CurrentAmount = coin.CurrentValueUsd * coin.Quantity;

            if (coins.Count == 1) coin.PortfolioPercentage = 100;
            if (coins.Count > 1) coin.PortfolioPercentage = Math.Round((coin.AmountInvested * 100) / totalAmountInvested, 2);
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

                        if (dataGridView.Columns[col].DataPropertyName == "ProfitValue")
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
