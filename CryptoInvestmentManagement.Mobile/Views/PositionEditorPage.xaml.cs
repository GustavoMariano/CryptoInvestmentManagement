#if ANDROID
using Android.Text.Method;
using Android.Widget;
#endif

using CryptoInvestmentManagement.Mobile.Controls;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class PositionEditorPage : ContentPage
{
    private readonly KeyboardInsets _keyboard;

    internal PositionEditorPage()
    {
        InitializeComponent();
        _keyboard = new KeyboardInsets(EditorLayout);
    }

    private void ConfigureNumericInput(object? sender, FocusEventArgs args)
    {
#if ANDROID
        if (args.IsFocused && sender is Entry { IsReadOnly: false, Handler.PlatformView: EditText input })
        {
            // The Android keyboard locale can differ from the app's financial input culture.
            var keyboardType = input.InputType;
            input.KeyListener = DigitsKeyListener.GetInstance("0123456789+-.,");
            input.SetRawInputType(keyboardType);
        }
#endif
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _keyboard.Attach();
    }

    protected override void OnDisappearing()
    {
        _keyboard.Detach();
        base.OnDisappearing();
    }
}
