using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class WorkspacePage : ContentPage
{
    internal WorkspacePage(WorkspaceViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
