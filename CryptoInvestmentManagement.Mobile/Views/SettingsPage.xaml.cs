using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class SettingsPage : ContentPage
{
    internal SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
