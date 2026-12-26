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
