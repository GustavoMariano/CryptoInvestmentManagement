using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.UI.Shared;

namespace CryptoInvestmentManagement.UI;

public partial class TableCoinsControl : UserControl
{
    private readonly Dictionary<string, SortOrder> _columnSortStates = new();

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
            new DataGridViewTextBoxColumn { Name = "Id", DataPropertyName = nameof(PositionValuation.Id), HeaderText = "Id", Visible = false, Width = 0},
            new DataGridViewTextBoxColumn { Name = "PortfolioPercentage", DataPropertyName = nameof(PositionValuation.InvestedWeightPercentage), HeaderText = "% Invested", DefaultCellStyle = new DataGridViewCellStyle { Format = "0.##'%'" }, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells},
            new DataGridViewTextBoxColumn { Name = "Symbol", DataPropertyName = nameof(PositionValuation.Symbol), HeaderText = "Crypto"},
            new DataGridViewTextBoxColumn { Name = "Quantity", DataPropertyName = nameof(PositionValuation.Quantity), HeaderText = "Quantity"},
            new DataGridViewTextBoxColumn { Name = "CurrentValueUsd", DataPropertyName = nameof(PositionValuation.UnitPriceUsd), HeaderText = "Current Value USD", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AveragePurchaseValue", DataPropertyName = nameof(PositionValuation.AveragePurchaseValue), HeaderText = "Average Purchase Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AmountInvested", DataPropertyName = nameof(PositionValuation.AmountInvested), HeaderText = "Amount Invested", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "ProfitValue", DataPropertyName = nameof(PositionValuation.UnrealizedProfit), HeaderText = "Profit Value", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "TargetProfitPrice", DataPropertyName = nameof(PositionValuation.TargetProfitPrice), HeaderText = "Target Profit", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "CurrentAmount", DataPropertyName = nameof(PositionValuation.CurrentValue), HeaderText = "Current Amount", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "ProfitPercentage", DataPropertyName = nameof(PositionValuation.ReturnPercentage), HeaderText = "% Profit", DefaultCellStyle = new DataGridViewCellStyle { Format = "0.##'%'" }, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells}
        };

        return columns;
    }

    public void UpdateGrid(List<PositionValuation> positions)
    {
        dataGridCoins.DataSource = null;
        dataGridCoins.DataSource = positions;
    }

    internal int GetSelectedId() => dataGridCoins.SelectedId<int>();

    private void DataGridCoins_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0)
            return;

        if (e.Value is null)
        {
            e.Value = "—";
            e.FormattingApplied = true;
            return;
        }

        if (e.Value is not decimal value || e.CellStyle is not { } style)
            return;

        var column = dataGridCoins.Columns[e.ColumnIndex];
        var columnName = column.DataPropertyName;
        if (columnName == nameof(PositionValuation.UnrealizedProfit) && value != 0m)
            style.BackColor = value > 0m ? Color.LightGreen : Color.LightCoral;

        if (columnName == nameof(PositionValuation.CurrentValue) &&
            dataGridCoins.Rows[e.RowIndex].DataBoundItem is PositionValuation { TargetProfitPrice: > 0m } row)
        {
            // Preserve the existing visual comparison with the raw legacy target.
            if (value >= row.TargetProfitPrice)
                style.BackColor = Color.LightGreen;
            else if (value >= row.TargetProfitPrice * 0.8m)
                style.BackColor = Color.LightYellow;
            else
                style.BackColor = Color.LightCoral;
        }

        var magnitude = Math.Abs(value);
        var isUnitPrice = columnName is nameof(PositionValuation.UnitPriceUsd) or nameof(PositionValuation.AveragePurchaseValue);
        if ((isUnitPrice && magnitude is > 0m and < 1m) ||
            (column.DefaultCellStyle.Format == "$ #,0.00" && magnitude is > 0m and < 0.01m))
        {
            e.Value = "$ " + DecimalInput.Format(value, CultureInfo.CurrentCulture);
            e.FormattingApplied = true;
        }
    }

    private void dataGridCoins_ColumnHeaderMouseDoubleClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.ColumnIndex >= dataGridCoins.Columns.Count) return;

        string columnName = dataGridCoins.Columns[e.ColumnIndex].DataPropertyName;

        if (string.IsNullOrEmpty(columnName)) return;

        if (dataGridCoins.DataSource is not List<PositionValuation> positions) return;

        var property = typeof(PositionValuation).GetProperty(columnName);
        if (property is null) return;

        if (!_columnSortStates.TryGetValue(columnName, out var currentSortOrder))
            currentSortOrder = SortOrder.None;

        var descending = currentSortOrder == SortOrder.None || currentSortOrder == SortOrder.Ascending;
        var newSortOrder = descending ? SortOrder.Descending : SortOrder.Ascending;

        _columnSortStates[columnName] = newSortOrder;

        var sorted = descending
            ? positions.OrderByDescending(row => property.GetValue(row))
            : positions.OrderBy(row => property.GetValue(row));
        UpdateGrid(sorted.ToList());
        dataGridCoins.Columns[e.ColumnIndex].HeaderCell.SortGlyphDirection = newSortOrder;
    }
}
