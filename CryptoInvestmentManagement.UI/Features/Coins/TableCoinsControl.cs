using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Portfolio;
using CryptoInvestmentManagement.Services.MarketData;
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
        dataGridCoins.CellToolTipTextNeeded += (_, args) =>
        {
            if (args.RowIndex >= 0 && dataGridCoins.Columns["QuoteState"] is { } quoteColumn &&
                args.ColumnIndex == quoteColumn.Index &&
                dataGridCoins.Rows[args.RowIndex].DataBoundItem is PortfolioGridRow row)
                args.ToolTipText = row.QuoteDetail;
        };
    }

    public static DataGridViewColumn[] GetColumns()
    {
        var columns = new DataGridViewColumn[]
        {
            new DataGridViewTextBoxColumn { Name = "Id", DataPropertyName = nameof(PortfolioGridRow.Id), HeaderText = "Id", Visible = false, Width = 0},
            new DataGridViewTextBoxColumn { Name = "PortfolioPercentage", DataPropertyName = nameof(PortfolioGridRow.InvestedWeightPercentage), HeaderText = "% Invested", DefaultCellStyle = new DataGridViewCellStyle { Format = "0.##'%'" }, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells},
            new DataGridViewTextBoxColumn { Name = "Symbol", DataPropertyName = nameof(PortfolioGridRow.Symbol), HeaderText = "Crypto"},
            new DataGridViewTextBoxColumn { Name = "Quantity", DataPropertyName = nameof(PortfolioGridRow.Quantity), HeaderText = "Quantity"},
            new DataGridViewTextBoxColumn { Name = "CurrentValueUsd", DataPropertyName = nameof(PortfolioGridRow.UnitPrice), HeaderText = "Unit Price (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AveragePurchaseValue", DataPropertyName = nameof(PortfolioGridRow.AveragePurchaseValue), HeaderText = "Average Purchase Value (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "AmountInvested", DataPropertyName = nameof(PortfolioGridRow.AmountInvested), HeaderText = "Amount Invested (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "ProfitValue", DataPropertyName = nameof(PortfolioGridRow.UnrealizedProfit), HeaderText = "Profit Value (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "TargetProfitPrice", DataPropertyName = nameof(PortfolioGridRow.TargetProfitPrice), HeaderText = "Target Profit (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "CurrentAmount", DataPropertyName = nameof(PortfolioGridRow.CurrentValue), HeaderText = "Current Amount (USD)", DefaultCellStyle = new DataGridViewCellStyle { Format = "$ #,0.00" }},
            new DataGridViewTextBoxColumn { Name = "QuoteState", DataPropertyName = nameof(PortfolioGridRow.QuoteState), HeaderText = "Quote", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells },
            new DataGridViewTextBoxColumn { Name = "ProfitPercentage", DataPropertyName = nameof(PortfolioGridRow.ReturnPercentage), HeaderText = "% Profit", DefaultCellStyle = new DataGridViewCellStyle { Format = "0.##'%'" }, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells}
        };

        return columns;
    }

    internal void UpdateGrid(PortfolioSummary portfolio, MarketSnapshot snapshot) =>
        BindRows(portfolio.Positions.Select(row => new PortfolioGridRow(row, snapshot.ForSymbol(row.Symbol))).ToList());

    private void BindRows(List<PortfolioGridRow> positions)
    {
        var selected = GetSelectedId();
        dataGridCoins.DataSource = null;
        dataGridCoins.DataSource = positions;
        foreach (DataGridViewRow row in dataGridCoins.Rows)
        {
            if (row.DataBoundItem is PortfolioGridRow position && position.Id == selected)
                row.Selected = true;
        }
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
        if (columnName == nameof(PortfolioGridRow.UnrealizedProfit) && value != 0m)
            style.BackColor = value > 0m ? Color.LightGreen : Color.LightCoral;

        if (columnName == nameof(PortfolioGridRow.CurrentValue) &&
            dataGridCoins.Rows[e.RowIndex].DataBoundItem is PortfolioGridRow { TargetProfitPrice: decimal target } &&
            target > 0m)
        {
            // Preserve the existing visual comparison with the raw legacy target.
            if (value >= target)
                style.BackColor = Color.LightGreen;
            else if (value >= target * 0.8m)
                style.BackColor = Color.LightYellow;
            else
                style.BackColor = Color.LightCoral;
        }

        var magnitude = Math.Abs(value);
        var isUnitPrice = columnName is nameof(PortfolioGridRow.UnitPrice) or nameof(PortfolioGridRow.AveragePurchaseValue);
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

        if (dataGridCoins.DataSource is not List<PortfolioGridRow> positions) return;

        var property = typeof(PortfolioGridRow).GetProperty(columnName);
        if (property is null) return;

        if (!_columnSortStates.TryGetValue(columnName, out var currentSortOrder))
            currentSortOrder = SortOrder.None;

        var descending = currentSortOrder == SortOrder.None || currentSortOrder == SortOrder.Ascending;
        var newSortOrder = descending ? SortOrder.Descending : SortOrder.Ascending;

        _columnSortStates[columnName] = newSortOrder;

        var sorted = descending
            ? positions.OrderByDescending(row => property.GetValue(row))
            : positions.OrderBy(row => property.GetValue(row));
        BindRows(sorted.ToList());
        dataGridCoins.Columns[e.ColumnIndex].HeaderCell.SortGlyphDirection = newSortOrder;
    }
}
