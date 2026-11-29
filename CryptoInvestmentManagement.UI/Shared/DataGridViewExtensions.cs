using System.Diagnostics.CodeAnalysis;

namespace CryptoInvestmentManagement.UI.Shared;

public static class DataGridViewExtensions
{
    public static void ZebraStripedTableSetting(this DataGridView grid)
    {
        Font font = new Font("Microsoft Sans Serif", 8.25F, FontStyle.Regular, GraphicsUnit.Point, 0);
        grid.Disposed += (_, _) => font.Dispose();

        DataGridViewCellStyle linhaEscura = new DataGridViewCellStyle()
        {
            BackColor = Color.LightGray,
            Font = font,
            ForeColor = Color.Black,
            SelectionBackColor = Color.LightYellow,
            SelectionForeColor = Color.Black
        };

        grid.AlternatingRowsDefaultCellStyle = linhaEscura;

        DataGridViewCellStyle linhaClara = new DataGridViewCellStyle()
        {
            BackColor = Color.White,
            Font = font,
            SelectionBackColor = Color.LightYellow,
            SelectionForeColor = Color.Black
        };

        grid.RowsDefaultCellStyle = linhaClara;
    }

    public static void ConfigureTableReadOnly(this DataGridView grid)
    {
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;

        grid.BorderStyle = BorderStyle.None;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;

        grid.MultiSelect = false;
        grid.ReadOnly = true;

        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoGenerateColumns = false;

        grid.AllowUserToResizeRows = false;

        grid.RowsAdded += (sender, e) =>
        {
            grid.ClearSelection();
        };

        grid.RowsRemoved += (sender, e) =>
        {
            grid.ClearSelection();
        };
    }

    [return: MaybeNull]
    public static T SelectedId<T>(this DataGridView grid)
    {
        const int firstLine = 0, firstColumn = 0;
        if (grid.SelectedRows.Count == 0)
            return default;

        var value = grid.SelectedRows[firstLine].Cells[firstColumn].Value;
        return value is null ? default : (T?)Convert.ChangeType(value, typeof(T));
    }
}
