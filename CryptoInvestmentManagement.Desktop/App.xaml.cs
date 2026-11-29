using System.ComponentModel;
using System.Windows;
using System.Windows.Markup;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Desktop.Views;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Services.Diagnostics;
#if DEBUG
using CryptoInvestmentManagement.Desktop.Development;
#endif

namespace CryptoInvestmentManagement.Desktop;

public partial class App : Application
{
    private readonly Func<DesktopLaunchOptions, DesktopServices> _createServices;
    private DesktopServices? _services;
    private MainViewModel? _shell;

    public App() : this(options => options.ValidationRoot is { } path
        ? new DesktopServices(path)
        : DesktopServices.CreateProduction())
    {
    }

    internal App(Func<DesktopLaunchOptions, DesktopServices> createServices) => _createServices = createServices;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var localization = LocalizationSource.Shared;
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        try
        {
            if (ApplicationActivity.IsMaintenanceInProgress())
            {
                MessageBox.Show(localization["MaintenanceInProgress"], localization["WindowTitle"],
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(1);
                return;
            }
            var options = DesktopLaunchOptions.Parse(e.Args);
            var services = _services = _createServices(options);
            var dialogs = new PortfolioDialogs(() => MainWindow, localization, options.ValidationRoot);
            var portfolio = new PortfolioViewModel(services, localization, dialogs);
            _shell = new MainViewModel(services.Settings, localization, portfolio, services.Diagnostics,
                new ManagementDialogs(() => MainWindow, localization, options.ValidationRoot));
            DesktopThemeManager.Apply(this, _shell.Theme);

            var window = new MainWindow { DataContext = _shell };
            MainWindow = window;
            SetWindowLanguage(window);
            _shell.PropertyChanged += OnPresentationChanged;
            window.Show();
            if (!await WalletStartup.PrepareAsync(window, services.Wallet, services.Diagnostics, localization, services.ShutdownToken))
            {
                window.Close();
                return;
            }
            await portfolio.InitializeAsync(_shell.Preferences);
            services.ShutdownToken.ThrowIfCancellationRequested();
#if DEBUG
            if (options.ShowCharts)
            {
                var charts = new ChartValidationWindow(localization) { Owner = window };
                SetWindowLanguage(charts);
                charts.Show();
            }
#endif
        }
        catch (OperationCanceledException) when (_services?.ShutdownToken.IsCancellationRequested == true)
        {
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
        try
        {
            if (_shell is not null)
            {
                _shell.PropertyChanged -= OnPresentationChanged;
                _shell.Portfolio.Dispose();
            }
        }
        finally
        {
            try
            {
                _services?.Dispose();
            }
            finally
            {
                base.OnExit(e);
            }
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
