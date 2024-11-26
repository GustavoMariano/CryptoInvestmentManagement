using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Enums;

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
        comboBoxExchanges.DataSource = Enum.GetValues(typeof(EExchanges));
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
            comboBoxExchanges.SelectedItem = Enum.Parse<EExchanges>(coin.Exchange);
        }
    }

    private void buttonSave_Click(object sender, EventArgs e)
    {
        string symbol = textBoxSymbol.Text;
        decimal quantity = string.IsNullOrEmpty(textBoxQuantity.Text) ? 0 : Convert.ToDecimal(textBoxQuantity.Text);
        decimal amountInvested = string.IsNullOrEmpty(textBoxQuantity.Text) ? 0 : Convert.ToDecimal(textBoxAmountInvested.Text);
        string exchange = comboBoxExchanges.Text;

        Coin = new(id, symbol, quantity, amountInvested, exchange);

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

    private void comboBoxExchanges_SelectedIndexChanged(object sender, EventArgs e)
    {
        if (comboBoxExchanges.Text == EExchanges.CoinGecko.ToString())
        {
            MessageBox.Show("To check the value on CoinGecko, the \"Name\" field must be correct. Ensure you are using the proper name.\r\nFor example, the correct name is \"dog-go-to-the-moon-rune\" not DOGE or DOG.", "Atention!", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            labelSymbol.Text = "Name";
        }

        if (comboBoxExchanges.Text == EExchanges.Binance.ToString())
            labelSymbol.Text = "Symbol";
    }
}
