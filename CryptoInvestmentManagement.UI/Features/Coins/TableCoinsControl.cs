using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.UI.Shared;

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
            new DataGridViewTextBoxColumn { DataPropertyName = "Id", HeaderText = "Id", Visible = false, Width = 0},
            new DataGridViewTextBoxColumn { DataPropertyName = "PortfolioPercentage", HeaderText = "% Portfolio", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells},
            new DataGridViewTextBoxColumn { DataPropertyName = "Symbol", HeaderText = "Crypto"},
            new DataGridViewTextBoxColumn { DataPropertyName = "Quantity", HeaderText = "Quantity"},
            new DataGridViewTextBoxColumn { DataPropertyName = "AmountInvested", HeaderText = "Amount Invested", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { DataPropertyName = "CurrentValueUsd", HeaderText = "Current Value USD", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { DataPropertyName = "AveragePurchaseValue", HeaderText = "Average Purchase Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { DataPropertyName = "ProfitValue", HeaderText = "Profit Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { DataPropertyName = "ProfitPercentage", HeaderText = "% Profit", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells}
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
        if (dataGridCoins.Columns[e.ColumnIndex].DataPropertyName == "ProfitValue")
            if (e.Value != null && e.Value is decimal profitValue)
                if (profitValue > 0)
                    e.CellStyle.BackColor = Color.LightGreen;
                else if (profitValue < 0)
                    e.CellStyle.BackColor = Color.LightCoral;
    }

    private void dataGridCoins_CellFormatting_1(object sender, DataGridViewCellFormattingEventArgs e)
    {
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
    }
}
