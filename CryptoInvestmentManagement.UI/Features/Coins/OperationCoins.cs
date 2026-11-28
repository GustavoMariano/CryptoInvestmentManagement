using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Features.Coins;
using OfficeOpenXml;

namespace CryptoInvestmentManagement.UI.Feature.Coins;

public class OperationCoins
{
    private readonly CoinAppService _coinsService;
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

    public List<Coin> GetPositions() => _coinsService.GetAllCoins();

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
