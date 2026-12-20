using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
#if ANDROID
using Android.Text.Method;
#endif

namespace CryptoInvestmentManagement.Mobile.Controls;

internal sealed class DecimalEntry : Entry
{
    public static readonly BindableProperty CultureProperty = BindableProperty.Create(
        nameof(Culture), typeof(CultureInfo), typeof(DecimalEntry), CultureInfo.InvariantCulture);

    public CultureInfo Culture
    {
        get => (CultureInfo)GetValue(CultureProperty);
        set => SetValue(CultureProperty, value);
    }

    public bool IsNormalizing { get; private set; }

    public DecimalEntry()
    {
        Keyboard = Keyboard.Numeric;
        Unfocused += NormalizeOnBlur;
#if ANDROID
        Focused += AllowUnfilteredInput;
#endif
    }

    private void NormalizeOnBlur(object? sender, FocusEventArgs args)
    {
        if (IsReadOnly || Text is not { } text)
            return;
        var normalized = DecimalInput.NormalizeUser(text, Culture);
        if (normalized == text)
            return;

        IsNormalizing = true;
        try { Text = normalized; }
        finally { IsNormalizing = false; }
    }

#if ANDROID
    private void AllowUnfilteredInput(object? sender, FocusEventArgs args)
    {
        if (IsReadOnly || Handler?.PlatformView is not Android.Widget.EditText input)
            return;

        // Retain the numeric IME while letting the shared parser see the original pasted text.
        var keyboardType = input.InputType;
        input.KeyListener = TextKeyListener.GetInstance(autotext: false, TextKeyListener.Capitalize.None);
        input.SetRawInputType(keyboardType);
    }
#endif
}
