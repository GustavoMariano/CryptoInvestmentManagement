using System.Globalization;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.UI.Features.Coins;

public partial class AddCoin : Form
{
    private readonly CultureInfo _inputCulture = CultureInfo.CurrentCulture;

    public AddCoin(string title, Coin? position = null)
    {
        InitializeComponent();
        Text = title;
        labelTitle.Text = title.ToUpper(_inputCulture);
        Coin = position;

        if (position is null)
            return;

        textBoxSymbol.Text = position.Symbol;
        textBoxQuantity.Text = DecimalInput.Format(position.Quantity, _inputCulture);
        textBoxAmountInvested.Text = DecimalInput.Format(position.AmountInvested, _inputCulture);
        textBoxTargetProfitPrice.Text = DecimalInput.Format(position.TargetProfitPrice, _inputCulture);
    }

    public Coin? Coin { get; private set; }

    private void buttonSave_Click(object? sender, EventArgs e)
    {
        if (!TryReadNumber(textBoxQuantity, "Quantity", out var quantity) ||
            !TryReadNumber(textBoxAmountInvested, "Amount Invested", out var amountInvested) ||
            !TryReadNumber(textBoxTargetProfitPrice, "Target Profit", out var targetProfitPrice, allowEmpty: true))
            return;

        var position = new Coin(Coin?.Id ?? 0, textBoxSymbol.Text, quantity, amountInvested, targetProfitPrice);
        var errors = position.Validate();
        if (errors.Length > 0)
        {
            ShowValidationError(errors);
            return;
        }

        Coin = position;
    }

    private bool TryReadNumber(TextBox field, string name, out decimal value, bool allowEmpty = false)
    {
        if (allowEmpty && string.IsNullOrWhiteSpace(field.Text))
        {
            value = 0m;
            return true;
        }

        if (DecimalInput.TryParse(field.Text, _inputCulture, out value))
            return true;

        ShowValidationError($"Enter a valid {name} without thousands separators.");
        field.Focus();
        return false;
    }

    private void ShowValidationError(string message)
    {
        MessageBox.Show(this, message, "Check position", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
        DialogResult = DialogResult.None;
    }

    private void textBoxQuantity_KeyPress(object? sender, KeyPressEventArgs e) => FilterDecimalInput(e);
    private void textBoxAmountInvested_KeyPress(object? sender, KeyPressEventArgs e) => FilterDecimalInput(e);
    private void textBoxTargetProfitPercentage_KeyPress(object? sender, KeyPressEventArgs e) => FilterDecimalInput(e);

    private void FilterDecimalInput(KeyPressEventArgs e)
    {
        var format = _inputCulture.NumberFormat;
        if (!char.IsControl(e.KeyChar) && !char.IsAsciiDigit(e.KeyChar) &&
            !format.NumberDecimalSeparator.Contains(e.KeyChar) &&
            !format.NegativeSign.Contains(e.KeyChar) && !format.PositiveSign.Contains(e.KeyChar))
            e.Handled = true;
    }
}
