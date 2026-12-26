using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Desktop.Controls;

public static class DecimalField
{
    public static readonly DependencyProperty NormalizeProperty = DependencyProperty.RegisterAttached(
        "Normalize", typeof(bool), typeof(DecimalField), new PropertyMetadata(false, OnNormalizeChanged));

    public static bool GetNormalize(DependencyObject input) => (bool)input.GetValue(NormalizeProperty);
    public static void SetNormalize(DependencyObject input, bool value) => input.SetValue(NormalizeProperty, value);

    private static void OnNormalizeChanged(DependencyObject input, DependencyPropertyChangedEventArgs args)
    {
        if (input is not TextBox textBox)
            return;
        if ((bool)args.NewValue)
            textBox.LostKeyboardFocus += NormalizeOnBlur;
        else
            textBox.LostKeyboardFocus -= NormalizeOnBlur;
    }

    private static void NormalizeOnBlur(object sender, KeyboardFocusChangedEventArgs args)
    {
        if (sender is not TextBox { IsReadOnly: false, IsKeyboardFocusWithin: false } input)
            return;

        var culture = CultureInfo.GetCultureInfo(input.Language.IetfLanguageTag);
        var normalized = DecimalInput.NormalizeUser(input.Text, culture);
        if (normalized != input.Text)
            input.SetCurrentValue(TextBox.TextProperty, normalized);
    }
}
