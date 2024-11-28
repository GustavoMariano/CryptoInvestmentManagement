using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.UI.Shared;
using Microsoft.EntityFrameworkCore.Metadata.Internal;

namespace CryptoInvestmentManagement.UI;

public partial class TableCoinsControl : UserControl
{

    public TableCoinsControl()
    {
        InitializeComponent();
        dataGridCoins.ZebraStripedTableSetting();
        dataGridCoins.ConfigureTableReadOnly();
        dataGridCoins.Columns.AddRange(GetColumns());
        dataGridCoins.CellFormatting += DataGridCoins_CellFormatting;
    }

    public static DataGridViewColumn[] GetColumns()
    {
        var columns = new DataGridViewColumn[]
        {
            new DataGridViewTextBoxColumn { Name = "Id", DataPropertyName = "Id", HeaderText = "Id", Visible = false, Width = 0},
            new DataGridViewTextBoxColumn { Name = "PortfolioPercentage", DataPropertyName = "PortfolioPercentage", HeaderText = "% Portfolio", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells},
            new DataGridViewTextBoxColumn { Name = "Symbol", DataPropertyName = "Symbol", HeaderText = "Crypto"},
            new DataGridViewTextBoxColumn { Name = "Quantity", DataPropertyName = "Quantity", HeaderText = "Quantity"},
            new DataGridViewTextBoxColumn { Name = "CurrentValueUsd", DataPropertyName = "CurrentValueUsd", HeaderText = "Current Value USD", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AveragePurchaseValue", DataPropertyName = "AveragePurchaseValue", HeaderText = "Average Purchase Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AmountInvested", DataPropertyName = "AmountInvested", HeaderText = "Amount Invested", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "ProfitValue", DataPropertyName = "ProfitValue", HeaderText = "Profit Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "TargetProfitPrice", DataPropertyName = "TargetProfitPrice", HeaderText = "Target Profit", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "CurrentAmount", DataPropertyName = "CurrentAmount", HeaderText = "Current Amount", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "ProfitPercentage", DataPropertyName = "ProfitPercentage", HeaderText = "% Profit", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells}
        };

        return columns;
    }

    public void UpdateGrid(List<Coin> coins)
    {
        dataGridCoins.DataSource = null;
        dataGridCoins.DataSource = coins;
    }

    internal int GetSelectedId()
    {
        return dataGridCoins.SelectedId<int>();
    }

    private void DataGridCoins_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;

        var columnName = dataGridCoins.Columns[e.ColumnIndex].DataPropertyName;

        if (dataGridCoins.Columns[e.ColumnIndex].DataPropertyName == "ProfitValue")
            if (e.Value != null && e.Value is decimal profitValue)
                if (profitValue > 0)
                    e.CellStyle.BackColor = Color.LightGreen;
                else if (profitValue < 0)
                    e.CellStyle.BackColor = Color.LightCoral;

        dataGridCoins.CellFormatting += (sender, e) =>
        {
            if ((dataGridCoins.Columns[e.ColumnIndex].DataPropertyName == "CurrentValueUsd"
            || dataGridCoins.Columns[e.ColumnIndex].DataPropertyName == "AveragePurchaseValue") && e.Value is decimal value)
            {
                if (value < 1 && value > 0)
                    e.Value = value.ToString("0.####");
                else
                    e.Value = value.ToString("$ #,0.00");
                e.FormattingApplied = true;
            }
        };

        if (columnName == "CurrentAmount")
        {
            var row = dataGridCoins.Rows[e.RowIndex];
            var currentAmount = row.Cells["CurrentAmount"].Value as decimal?;
            var targetProfitPrice = row.Cells["TargetProfitPrice"].Value as decimal?;

            if (currentAmount.HasValue && targetProfitPrice.HasValue && targetProfitPrice > 0)
            {
                decimal diffPercentage = (currentAmount.Value - targetProfitPrice.Value) / targetProfitPrice.Value;

                if (currentAmount >= targetProfitPrice)
                    e.CellStyle.BackColor = Color.LightGreen;
                else if (diffPercentage >= -0.2m)
                    e.CellStyle.BackColor = Color.LightYellow;
                else
                    e.CellStyle.BackColor = Color.LightCoral;
            }
        }
    }
}
