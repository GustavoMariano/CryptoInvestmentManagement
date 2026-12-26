using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Resources.Styles;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace CryptoInvestmentManagement.Mobile;

public sealed class App : Application
{
    private readonly IServiceScopeFactory _scopes;

    public App(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
        UserAppTheme = AppTheme.Dark;
        Resources.MergedDictionaries.Add(new MobileStyles());
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider.GetRequiredService<MobileServices>();
        var preferences = scope.ServiceProvider.GetRequiredService<MobilePreferences>();
        var portfolio = scope.ServiceProvider.GetRequiredService<PortfolioState>();
        var shell = scope.ServiceProvider.GetRequiredService<AppShell>();
        var window = new Window(shell) { Title = "CIM" };
        var cycle = new ForegroundCycle(async token =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await services.RunForegroundAsync(settings =>
                    {
                        var epoch = services.PublicationEpoch;
                        Publish(() =>
                        {
                            if (epoch == services.PublicationEpoch)
                            {
                                if (!preferences.IsReady)
                                    preferences.Initialize(settings);
                                else if (preferences.Settings != settings)
                                    preferences.Apply(settings);
                            }
                        }, token);
                    },
                    snapshot =>
                    {
                        var epoch = services.PublicationEpoch;
                        Publish(() =>
                        {
                            if (epoch == services.PublicationEpoch)
                                portfolio.Apply(snapshot);
                        }, token);
                    }, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                services.Diagnostics.TryWrite(DiagnosticEvent.WalletStartup, error);
                Publish(() => portfolio.Apply(null), token);
            }
        }, error => services.Diagnostics.TryWrite(DiagnosticEvent.WalletStartup, error));

        preferences.PropertyChanged += UpdateTheme;
        window.Activated += (_, _) => cycle.Start();
        window.Resumed += (_, _) => cycle.Start();
        window.Deactivated += (_, _) => cycle.Stop();
        window.Stopped += (_, _) => cycle.Stop();
        window.Destroying += OnDestroying;
        return window;

        void UpdateTheme(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MobilePreferences.Settings))
                UserAppTheme = preferences.Settings.Theme == DesktopTheme.Dark ? AppTheme.Dark : AppTheme.Light;
        }

        void Publish(Action update, CancellationToken token)
        {
            if (!token.IsCancellationRequested)
                window.Dispatcher.Dispatch(() =>
                {
                    if (!token.IsCancellationRequested)
                        update();
                });
        }

        async void OnDestroying(object? sender, EventArgs args)
        {
            window.Destroying -= OnDestroying;
            preferences.PropertyChanged -= UpdateTheme;
            try { await cycle.DisposeAsync(); }
            finally { scope.Dispose(); }
        }
    }
}
