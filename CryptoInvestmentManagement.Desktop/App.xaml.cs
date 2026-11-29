using System.ComponentModel;
using System.Windows;
using System.Windows.Markup;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Desktop.Views;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;
#if DEBUG
using CryptoInvestmentManagement.Desktop.Development;
#endif

namespace CryptoInvestmentManagement.Desktop;

public partial class App : Application
{
    private DesktopServices? _services;
    private MainViewModel? _shell;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var localization = LocalizationSource.Shared;
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        try
        {
            var options = DesktopLaunchOptions.Parse(e.Args);
            _services = options.ValidationRoot is { } path ? new DesktopServices(path) : DesktopServices.CreateProduction();
            _shell = new MainViewModel(_services.Settings, localization, _services.Diagnostics);
            DesktopThemeManager.Apply(this, _shell.Theme);

            var window = new MainWindow { DataContext = _shell };
            MainWindow = window;
            SetWindowLanguage(window);
            _shell.PropertyChanged += OnPresentationChanged;
            window.Show();
#if DEBUG
            if (options.ShowCharts)
            {
                var charts = new ChartValidationWindow(localization) { Owner = window };
                SetWindowLanguage(charts);
                charts.Show();
            }
#endif
        }
        catch (Exception error)
        {
            var failure = OperationFailure.FromException(error);
            _services?.Diagnostics.TryWrite(DiagnosticEvent.WalletStartup, error, reason: (int)failure.Kind);
            MessageBox.Show($"{localization["StartupFailure"]}{Environment.NewLine}{localization.Describe(failure.Kind)}",
                localization["WindowTitle"], MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_shell is not null)
            _shell.PropertyChanged -= OnPresentationChanged;
        try
        {
            _services?.Dispose();
        }
        finally
        {
            base.OnExit(e);
        }
    }

    private void OnPresentationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainViewModel shell)
            return;

        if (args.PropertyName == nameof(MainViewModel.Theme))
            DesktopThemeManager.Apply(this, shell.Theme);
        else if (args.PropertyName == nameof(MainViewModel.Language))
        {
            foreach (Window window in Windows)
                SetWindowLanguage(window);
        }
    }

    private static void SetWindowLanguage(Window window) =>
        window.Language = XmlLanguage.GetLanguage(LocalizationSource.Shared.Culture.IetfLanguageTag);
}
