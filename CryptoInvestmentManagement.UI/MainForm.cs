using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Feature.Coins;

namespace CryptoInvestmentManagement.UI;

public partial class MainForm : Form
{
    private CoinAppService coinAppService;
    private OperationCoins operation;
    private UserControl table;

    public MainForm()
    {
        coinAppService = new CoinAppService();
        operation = new OperationCoins(coinAppService);
        table = operation.GetTable();
        InitializeComponent();
        ShowGrid();
    }

    private void ShowGrid()
    {
        table.Dock = DockStyle.Fill;
        splitContainer.Panel2.Controls.Clear();
        splitContainer.Panel2.Controls.Add(table);
    }

    private void buttonAdd_Click(object sender, EventArgs e)
    {
        operation.AddCoin();
    }

    private void buttonRemove_Click(object sender, EventArgs e)
    {
        operation.DeleteCoin();
    }

    private void buttonUpdate_Click(object sender, EventArgs e)
    {
        operation.UpdateCoin();
    }

    private void buttonExport_Click(object sender, EventArgs e)
    {
        if (table is UserControl userControl)
        {
            var dataGridView = userControl.Controls.OfType<DataGridView>().FirstOrDefault();

            if (dataGridView != null)
                operation.ExportToXLSX(dataGridView);
            else
                MessageBox.Show("The table could not be found for export.");
        }
    }

    private void buttonReload_Click(object sender, EventArgs e)
    {
        operation.GetTable();
        UpdateTotalLabels();
    }

    private void UpdateTotalLabels()
    {
        labelTotal.Text = $"Total Investment: {operation.totalAmountInvested.ToString("C2")}";
        labelCurrent.Text = $"Current Value: {operation.totalCurrentValue.ToString("C2")}";
        labelTargetProfit.Text = $"Total Target Profit: {operation.totalTargetProfit.ToString("C2")}";
    }
}
