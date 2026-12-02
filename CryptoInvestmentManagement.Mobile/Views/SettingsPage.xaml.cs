using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Infra.Settings;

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

    private void RefreshSelectionChanged(object? sender, EventArgs args)
    {
        if (sender is not Picker { SelectedIndex: >= 0 } picker ||
            BindingContext is not SettingsViewModel model || picker.SelectedIndex == model.RefreshSelection)
            return;

        var option = picker.SelectedIndex == 0 ? "refresh-off" : $"refresh-{LocalSettings.RefreshIntervals[picker.SelectedIndex - 1]}";
        if (model.ChangeCommand.CanExecute(option))
            model.ChangeCommand.Execute(option);
    }
}
