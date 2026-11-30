using System.Windows;
using System.Windows.Automation;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class PositionConfirmationWindow : Window
{
    public PositionConfirmationWindow(string title, string details, string notice, string action, string automationId)
    {
        InitializeComponent();
        Title = title;
        Details.Text = details;
        Notice.Text = notice;
        ConfirmAction.Content = action;
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetAutomationId(this, automationId);
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CloseClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
