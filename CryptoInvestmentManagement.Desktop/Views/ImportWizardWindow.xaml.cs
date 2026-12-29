using System.ComponentModel;
using System.Windows;
using CryptoInvestmentManagement.Desktop.ViewModels;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class ImportWizardWindow : Window
{
    private readonly ImportWizardViewModel _workflow;

    public ImportWizardWindow(ImportWizardViewModel workflow)
    {
        _workflow = workflow;
        InitializeComponent();
        DataContext = workflow;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_workflow.IsBusy)
        {
            e.Cancel = true;
            _workflow.Cancel();
        }
    }
}
