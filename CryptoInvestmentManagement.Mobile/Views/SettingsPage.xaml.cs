using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class SettingsPage : ContentPage
{
    internal SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    private void HistoryToggled(object? sender, ToggledEventArgs args)
    {
        if (BindingContext is SettingsViewModel model && model.RecordsHistory != args.Value)
        {
            var value = args.Value ? "history-on" : "history-off";
            if (model.ChangeCommand.CanExecute(value))
                model.ChangeCommand.Execute(value);
        }
    }
}
