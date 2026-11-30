using System.Windows;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.Views;

internal enum WalletSetupChoice { Cancel, Create, Import, Restore, Retry, Recover }

public partial class WalletSetupWindow : Window
{
    internal WalletSetupWindow(Window owner, LocalizationSource localization, bool recovery, OperationError? issue)
    {
        InitializeComponent();
        Owner = owner;
        Language = owner.Language;
        Heading.Text = localization[recovery ? "WalletOpenFailed" : "WalletSetupTitle"];
        Description.Text = localization[recovery ? "WalletRecoveryDescription" : "WalletSetupDescription"];
        Failure.Text = issue is { } error ? localization.Describe(error) : string.Empty;
        Failure.Visibility = issue.HasValue ? Visibility.Visible : Visibility.Collapsed;
        SetupChoices.Visibility = recovery ? Visibility.Collapsed : Visibility.Visible;
        RecoveryChoices.Visibility = recovery ? Visibility.Visible : Visibility.Collapsed;
    }

    internal WalletSetupChoice Choice { get; private set; }

    private void Choose(WalletSetupChoice choice)
    {
        Choice = choice;
        DialogResult = true;
    }

    private void CreateClick(object sender, RoutedEventArgs e) => Choose(WalletSetupChoice.Create);
    private void ImportClick(object sender, RoutedEventArgs e) => Choose(WalletSetupChoice.Import);
    private void RestoreClick(object sender, RoutedEventArgs e) => Choose(WalletSetupChoice.Restore);
    private void RetryClick(object sender, RoutedEventArgs e) => Choose(WalletSetupChoice.Retry);
    private void RecoverClick(object sender, RoutedEventArgs e) => Choose(WalletSetupChoice.Recover);
}
