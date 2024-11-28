using CryptoInvestmentManagement.Domain.Coins;

namespace CryptoInvestmentManagement.UI.Features.Coins;

public partial class AddCoin : Form
{
    private Coin coin;
    int id = 0;

    public AddCoin(string title)
    {
        InitializeComponent();

        this.Text = title;
        labelTitle.Text = title.ToUpper();
    }

    public Coin Coin
    {
        get
        {
            return coin;
        }
        set
        {
            coin = value;
            id = coin.Id;

            textBoxSymbol.Text = coin.Symbol;
            textBoxQuantity.Text = coin.Quantity.ToString();
            textBoxAmountInvested.Text = coin.AmountInvested.ToString();
            textBoxTargetProfitPrice.Text = coin.TargetProfitPrice.ToString();
        }
    }

    private void buttonSave_Click(object sender, EventArgs e)
    {
        string symbol = textBoxSymbol.Text;
        decimal quantity = string.IsNullOrEmpty(textBoxQuantity.Text) ? 0 : Convert.ToDecimal((textBoxQuantity.Text).Replace(",", "."));
        decimal amountInvested = string.IsNullOrEmpty(textBoxAmountInvested.Text) ? 0 : Convert.ToDecimal((textBoxAmountInvested.Text).Replace(",", "."));
        decimal targetProfitPrice = string.IsNullOrEmpty(textBoxTargetProfitPrice.Text) ? 0 : Convert.ToDecimal((textBoxTargetProfitPrice.Text).Replace(",", "."));

        Coin = new(id, symbol, quantity, amountInvested, targetProfitPrice);

        string returnValidation = Coin.Validate();

        if (returnValidation != "")
        {
            MessageBox.Show(returnValidation.Replace(".", ".\n"), "Atention!", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            DialogResult = DialogResult.None;
        }
    }

    private void textBoxQuantity_KeyPress(object sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && e.KeyChar != '.')
            e.Handled = true;

        if (e.KeyChar == '.' && textBoxQuantity.Text.Contains("."))
            e.Handled = true;
    }

    private void textBoxAmountInvested_KeyPress(object sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && e.KeyChar != '.')
            e.Handled = true;

        if (e.KeyChar == '.' && textBoxAmountInvested.Text.Contains("."))
            e.Handled = true;
    }

    private void textBoxTargetProfitPercentage_KeyPress(object sender, KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && e.KeyChar != '.')
            e.Handled = true;

        if (e.KeyChar == '.' && textBoxQuantity.Text.Contains("."))
            e.Handled = true;
    }
}
